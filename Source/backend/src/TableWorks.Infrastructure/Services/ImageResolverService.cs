using System.Net;
using System.Net.Sockets;
using Amazon.S3.Model;
using ASideNote.Application.Helpers;
using ASideNote.Application.Interfaces;
using ASideNote.Infrastructure.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ASideNote.Infrastructure.Services;

/// <summary>
/// Resolves image URLs found in notebook content to bytes for export (HTML/Markdown/DOCX).
/// SSRF hardening: HTTP fetches are limited to the app's own public storage host (R2 PublicBaseUrl),
/// https only, every resolved IP must be public (checked at connect time, so DNS rebinding can't
/// slip through), redirects are followed manually (max 3) and re-validated, and responses are
/// capped in time and size and must be a real raster image.
/// </summary>
public sealed class ImageResolverService : IImageResolver
{
    private const long MaxImageBytes = 10 * 1024 * 1024; // 10 MB
    private const int MaxRedirects = 3;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);

    private static readonly HashSet<string> AllowedImageContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp"
    };

    // One shared, locked-down client: no proxy, no cookies, no auto-redirects, and a ConnectCallback
    // that refuses to open a socket to any non-public address.
    private static readonly HttpClient SafeHttpClient = CreateSafeHttpClient();

    private readonly R2Options _r2Options;
    private readonly ILogger<ImageResolverService> _logger;
    private readonly IR2ClientProvider _r2Provider;

    public ImageResolverService(
        IOptions<R2Options> r2Options,
        ILogger<ImageResolverService> logger,
        IR2ClientProvider r2Provider)
    {
        _r2Options = r2Options.Value;
        _logger = logger;
        _r2Provider = r2Provider;
    }

    public async Task<byte[]?> GetImageBytesAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        url = url.Trim();
        if (url.StartsWith("//", StringComparison.Ordinal))
            url = "https:" + url;

        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return DecodeDataUrl(url, _logger);

        var s3 = _r2Provider.Client;
        if (_r2Options.IsConfigured && s3 is not null && IsOurR2Url(url))
        {
            var key = UrlToStorageKey(url);
            if (key is not null)
            {
                try
                {
                    var request = new GetObjectRequest
                    {
                        BucketName = _r2Options.Bucket!,
                        Key = key
                    };
                    using var response = await s3.GetObjectAsync(request, cancellationToken);
                    if (response.ContentLength > MaxImageBytes)
                        return null;
                    return await ReadWithLimitAsync(response.ResponseStream, MaxImageBytes, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to fetch image from R2 for key {Key}", key);
                    return null;
                }
            }
        }

        return await FetchViaHttpAsync(url, cancellationToken);
    }

    /// <summary>Decodes "data:image/(png|jpeg|gif|webp);base64,..." only, capped at MaxImageBytes and magic-byte checked.</summary>
    private static byte[]? DecodeDataUrl(string dataUrl, ILogger logger)
    {
        var commaIdx = dataUrl.IndexOf(',');
        if (commaIdx < 0)
            return null;

        var header = dataUrl[5..commaIdx]; // after "data:"
        var parts = header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var mediaType = parts.Length > 0 ? parts[0].ToLowerInvariant() : string.Empty;
        if (!AllowedImageContentTypes.Contains(mediaType) ||
            !parts.Skip(1).Any(p => p.Equals("base64", StringComparison.OrdinalIgnoreCase)))
        {
            logger.LogDebug("Refused data URL with media type {MediaType}", mediaType);
            return null;
        }

        var base64 = dataUrl[(commaIdx + 1)..];
        if ((long)base64.Length * 3 / 4 > MaxImageBytes)
            return null;

        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length > MaxImageBytes || !ImageMagicBytes.MatchesDeclaredType(bytes, mediaType))
                return null;
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private bool IsOurR2Url(string url)
    {
        if (string.IsNullOrWhiteSpace(_r2Options.PublicBaseUrl))
            return false;
        var baseUrl = _r2Options.PublicBaseUrl.TrimEnd('/') + "/";
        return url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase);
    }

    private string? UrlToStorageKey(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        string? key = null;
        if (!string.IsNullOrWhiteSpace(_r2Options.PublicBaseUrl))
        {
            var baseUrl = _r2Options.PublicBaseUrl.TrimEnd('/') + "/";
            if (url.StartsWith(baseUrl, StringComparison.OrdinalIgnoreCase))
                key = url[baseUrl.Length..].TrimStart('/').Split('?')[0];
        }
        if (key is null && !string.IsNullOrEmpty(_r2Options.Bucket) &&
            url.Contains($"/{_r2Options.Bucket}/", StringComparison.OrdinalIgnoreCase))
        {
            var idx = url.IndexOf($"/{_r2Options.Bucket}/", StringComparison.OrdinalIgnoreCase);
            key = url[(idx + _r2Options.Bucket!.Length + 2)..].Split('?')[0];
        }
        return string.IsNullOrEmpty(key) || !key.StartsWith("notebooks/", StringComparison.Ordinal) ? null : key;
    }

    private async Task<byte[]?> FetchViaHttpAsync(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(FetchTimeout);

        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!IsAllowedFetchUri(uri))
                {
                    _logger.LogDebug("Refused to fetch image from disallowed URL host {Host}", uri.Host);
                    return null;
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Accept.ParseAdd("image/png, image/jpeg, image/gif, image/webp");

                using var response = await SafeHttpClient.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                {
                    var location = response.Headers.Location;
                    if (location is null)
                        return null;
                    uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                    continue; // re-validated at the top of the loop
                }

                if (!response.IsSuccessStatusCode)
                    return null;

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (mediaType is null || !AllowedImageContentTypes.Contains(mediaType))
                {
                    _logger.LogDebug("Refused image fetch: content type {ContentType} not allowed", mediaType);
                    return null;
                }

                if (response.Content.Headers.ContentLength is > MaxImageBytes)
                    return null;

                await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                var bytes = await ReadWithLimitAsync(stream, MaxImageBytes, timeoutCts.Token);
                if (bytes is null)
                    return null;

                if (!ImageMagicBytes.MatchesDeclaredType(bytes, mediaType.ToLowerInvariant()))
                {
                    _logger.LogDebug("Refused image fetch: body does not match declared content type {ContentType}", mediaType);
                    return null;
                }

                return bytes;
            }

            _logger.LogDebug("Refused image fetch: too many redirects");
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to fetch image from URL");
            return null;
        }
    }

    /// <summary>
    /// Allowlist: https only, no embedded credentials, and the host must be the app's own public
    /// storage host (R2 PublicBaseUrl). With no PublicBaseUrl configured, no HTTP fetch is allowed.
    /// </summary>
    private bool IsAllowedFetchUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (string.IsNullOrWhiteSpace(_r2Options.PublicBaseUrl) ||
            !Uri.TryCreate(_r2Options.PublicBaseUrl.Trim(), UriKind.Absolute, out var storageBase))
            return false;

        return string.Equals(uri.IdnHost, storageBase.IdnHost, StringComparison.OrdinalIgnoreCase)
            && uri.Port == storageBase.Port;
    }

    private static async Task<byte[]?> ReadWithLimitAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        await using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (ms.Length + read > maxBytes)
                return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static HttpClient CreateSafeHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxResponseHeadersLength = 64, // KB
            ConnectCallback = async (context, cancellationToken) =>
            {
                // Resolve here and connect only to vetted addresses, so the IP we check is the IP we use.
                var host = context.DnsEndPoint.Host;
                var addresses = IPAddress.TryParse(host, out var literal)
                    ? new[] { literal }
                    : await Dns.GetHostAddressesAsync(host, cancellationToken);

                if (addresses.Length == 0 || !addresses.All(IsPublicAddress))
                    throw new HttpRequestException($"Blocked connection to non-public address for host '{host}'.");

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        return new HttpClient(handler) { Timeout = FetchTimeout };
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] switch
            {
                0 => false,                                    // 0.0.0.0/8
                10 => false,                                   // 10.0.0.0/8
                100 when b[1] is >= 64 and <= 127 => false,    // 100.64.0.0/10 (CGNAT)
                127 => false,                                  // 127.0.0.0/8
                169 when b[1] == 254 => false,                 // 169.254.0.0/16 (link-local incl. cloud metadata)
                172 when b[1] is >= 16 and <= 31 => false,     // 172.16.0.0/12
                192 when b[1] == 0 && b[2] == 0 => false,      // 192.0.0.0/24 (IETF protocol assignments)
                192 when b[1] == 168 => false,                 // 192.168.0.0/16
                198 when b[1] is 18 or 19 => false,            // 198.18.0.0/15 (benchmarking)
                >= 224 => false,                               // multicast, reserved, broadcast
                _ => true
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None) ||
                address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                return false;

            var b = address.GetAddressBytes();
            if ((b[0] & 0xfe) == 0xfc)                                           // fc00::/7 unique local
                return false;
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b)    // 64:ff9b::/96 NAT64
                return false;
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8)    // 2001:db8::/32 documentation
                return false;
            if (b.Take(12).All(x => x == 0))                                     // ::/96 (IPv4-compatible / unspecified)
                return false;

            return true;
        }

        return false;
    }
}
