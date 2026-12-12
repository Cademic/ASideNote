namespace ASideNote.Application.Interfaces;

/// <summary>
/// Server-side allowlist sanitizer for rich-text HTML (note and index-card title/content) applied on write,
/// behind the client's DOMPurify. Keeps only what the TipTap editor produces.
/// </summary>
public interface IRichTextSanitizer
{
    /// <summary>Returns sanitized HTML; null stays null.</summary>
    string? Sanitize(string? html);
}
