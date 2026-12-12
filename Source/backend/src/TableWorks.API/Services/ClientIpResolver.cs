using System.Net;

namespace ASideNote.API.Services;

/// <summary>
/// Resolves the real client IP for rate limiting behind Cloudflare -> Render proxy -> Kestrel.
/// Order: CF-Connecting-IP (if a valid IP), else the second-from-right X-Forwarded-For entry
/// (Render appends the address it saw, i.e. Cloudflare's edge, as the right-most entry; the one
/// before it is what Cloudflare reported; anything further left is client-controlled and never used),
/// else the socket's RemoteIpAddress. ForwardedHeaders middleware is deliberately not used: it would
/// trust the left-most entry and Render's proxy IPs aren't published for KnownProxies.
/// </summary>
public static class ClientIpResolver
{
    public const string CfConnectingIpHeader = "CF-Connecting-IP";
    public const string ForwardedForHeader = "X-Forwarded-For";

    public static string Resolve(HttpContext context) =>
        Resolve(
            context.Request.Headers[CfConnectingIpHeader].ToString(),
            context.Request.Headers[ForwardedForHeader].ToString(),
            context.Connection.RemoteIpAddress);

    public static string Resolve(string? cfConnectingIp, string? forwardedFor, IPAddress? remoteIp)
    {
        if (TryNormalize(cfConnectingIp, out var cf))
            return cf;

        if (!string.IsNullOrWhiteSpace(forwardedFor))
        {
            // Multiple X-Forwarded-For headers arrive comma-joined, so splitting covers both forms.
            var parts = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2 && TryNormalize(parts[^2], out var xff))
                return xff;
        }

        if (remoteIp is not null)
            return (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();

        return "unknown";
    }

    private static bool TryNormalize(string? value, out string ip)
    {
        ip = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var v = value.Trim();
        if (!IPAddress.TryParse(v, out var parsed))
            return false;
        // Reject "host:port" or other inputs IPAddress accepts loosely (e.g. "1"), keep canonical text.
        if (parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && v.Count(c => c == '.') != 3)
            return false;
        ip = (parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed).ToString();
        return true;
    }
}
