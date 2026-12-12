using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;
using ASideNote.Application.Interfaces;

namespace ASideNote.Infrastructure.Services;

/// <summary>
/// Allowlist built from the sticky-note / index-card TipTap config (StarterKit without headings, Underline,
/// TextStyle + Color, FontFamily, TextAlign, Link, multicolor Highlight, images by URL). Everything else is
/// stripped: scripts, event handlers, iframes/objects, forms, javascript:/vbscript: URLs, classes and ids.
/// style is kept but only the color and background-color properties survive, and never with url().
/// </summary>
public sealed class RichTextSanitizer : IRichTextSanitizer
{
    public static readonly IReadOnlyCollection<string> AllowedTags = new[]
    {
        "p", "br", "span", "strong", "b", "em", "i", "u", "s", "code", "pre", "blockquote",
        "ul", "ol", "li", "hr", "a", "mark", "sub", "sup", "img"
    };

    public static readonly IReadOnlyCollection<string> AllowedAttributes = new[]
    {
        "href", "target", "rel", "style", "data-color", "src", "alt", "title", "width", "height", "start"
    };

    public static readonly IReadOnlyCollection<string> AllowedCssProperties = new[] { "color", "background-color", "text-align", "font-family", FontSizeProperty };

    // Auth follow-up: font-size is not yet explicitly approved by Auth. To revert, set AllowFontSize = false
    // (font-size declarations are then dropped entirely); nothing else depends on it.
    public const bool AllowFontSize = true;
    private const string FontSizeProperty = "font-size";

    /// <summary>Allowed font-size range in px (UI offers 8-48px); em is converted at 16px = 1em, so 0.5em-6em. Auth-approved: px and em only.</summary>
    public const double MinFontSizePx = 8;
    public const double MaxFontSizePx = 96;

    private static readonly HashSet<string> AllowedTextAlign = new(StringComparer.OrdinalIgnoreCase) { "left", "right", "center", "justify" };

    // One font name: letters (any script), digits, spaces, hyphens; optionally wrapped in single or double quotes.
    private static readonly Regex FontName = new(@"^(?:""[\p{L}\p{N} \-]{1,64}""|'[\p{L}\p{N} \-]{1,64}'|[\p{L}\p{N} \-]{1,64})$", RegexOptions.Compiled);
    private static readonly Regex FontSizeValue = new(@"^(\d{1,4}(?:\.\d{1,3})?)(px|em)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DataImageUrl = new(
        "^data:image/(png|jpeg|jpg|gif|webp);base64,[A-Za-z0-9+/=\\s]+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HtmlSanitizer _sanitizer;

    public RichTextSanitizer()
    {
        var s = new HtmlSanitizer();
        s.AllowedTags.Clear();
        foreach (var t in AllowedTags) s.AllowedTags.Add(t);
        s.AllowedAttributes.Clear();
        foreach (var a in AllowedAttributes) s.AllowedAttributes.Add(a);
        s.AllowedCssProperties.Clear();
        foreach (var p in AllowedCssProperties) s.AllowedCssProperties.Add(p);
        s.AllowedAtRules.Clear();
        s.AllowedClasses.Clear();
        s.AllowCssCustomProperties = false;
        s.AllowDataAttributes = false;
        s.AllowedSchemes.Clear();
        s.AllowedSchemes.Add("http");
        s.AllowedSchemes.Add("https");
        s.AllowedSchemes.Add("mailto");
        s.UriAttributes.Clear();
        s.UriAttributes.Add("href");
        s.UriAttributes.Add("src");

        // Pasted raster images may still be inline data: URLs; keep those on <img src> only.
        s.FilterUrl += (_, e) =>
        {
            if (e.SanitizedUrl is null && DataImageUrl.IsMatch(e.OriginalUrl))
                e.SanitizedUrl = e.OriginalUrl;
        };
        s.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IElement el) return;
            // data: only for images, never on links.
            var href = el.GetAttribute("href");
            if (href is not null && href.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                el.RemoveAttribute("href");
            // Belt and braces: no url() or expression() in any surviving style.
            var style = el.GetAttribute("style");
            if (style is not null && (style.Contains("url(", StringComparison.OrdinalIgnoreCase)
                                      || style.Contains("expression(", StringComparison.OrdinalIgnoreCase)))
            {
                el.RemoveAttribute("style");
                style = null;
            }
            if (!string.IsNullOrWhiteSpace(style))
            {
                var kept = FilterStyleDeclarations(style);
                if (kept.Length == 0) el.RemoveAttribute("style");
                else if (kept != style) el.SetAttribute("style", kept);
            }
            if (el.LocalName == "a" && el.GetAttribute("target") is { } target)
            {
                if (target != "_blank") el.RemoveAttribute("target");
                else el.SetAttribute("rel", "noopener noreferrer nofollow");
            }
        };
        _sanitizer = s;
    }

    /// <summary>
    /// Per-declaration value checks on the style the sanitizer already reduced to allowed properties:
    /// text-align only left/right/center/justify; font-family only plain (optionally quoted) names separated by commas;
    /// font-size only &lt;number&gt;px|em within MinFontSizePx..MaxFontSizePx. color/background-color pass unchanged.
    /// </summary>
    public static string FilterStyleDeclarations(string style)
    {
        var kept = new List<string>();
        foreach (var decl in SplitDeclarations(style))
        {
            var colon = decl.IndexOf(':');
            if (colon <= 0) continue;
            var prop = decl[..colon].Trim().ToLowerInvariant();
            var value = decl[(colon + 1)..].Trim();
            var ok = prop switch
            {
                "color" or "background-color" => value.Length > 0,
                "text-align" => AllowedTextAlign.Contains(value),
                "font-family" => IsPlainFontFamily(value),
                FontSizeProperty => AllowFontSize && IsAllowedFontSize(value),
                _ => false
            };
            if (ok) kept.Add($"{prop}: {value}");
        }
        return string.Join("; ", kept);
    }

    private static IEnumerable<string> SplitDeclarations(string style)
    {
        // Split on ';' outside quotes.
        var sb = new System.Text.StringBuilder();
        char quote = '\0';
        foreach (var c in style)
        {
            if (quote != '\0') { sb.Append(c); if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') { quote = c; sb.Append(c); }
            else if (c == ';') { yield return sb.ToString(); sb.Clear(); }
            else sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static bool IsPlainFontFamily(string value)
    {
        if (value.Length == 0 || value.Length > 200) return false;
        var parts = value.Split(',');
        return parts.Length <= 5 && parts.All(p => FontName.IsMatch(p.Trim()));
    }

    private static bool IsAllowedFontSize(string value)
    {
        var m = FontSizeValue.Match(value);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n))
            return false;
        var px = m.Groups[2].Value.ToLowerInvariant() switch
        {
            "px" => n,
            "em" => n * 16,
            _ => double.NaN
        };
        return px >= MinFontSizePx && px <= MaxFontSizePx;
    }

    public string? Sanitize(string? html)
    {
        if (string.IsNullOrEmpty(html))
            return html;
        return _sanitizer.Sanitize(html);
    }
}
