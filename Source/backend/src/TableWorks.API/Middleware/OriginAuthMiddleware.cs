using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace ASideNote.API.Middleware;

/// <summary>
/// Cloudflare origin lock. When <c>ORIGIN_SHARED_SECRET</c> (config/env) is set, every request must carry an
/// <c>X-Origin-Auth</c> header equal to it; otherwise the request gets a bare 403 with an empty body.
/// When the value is unset or empty the check is disabled (no-op). <c>/health</c> and <c>/health/*</c> are exempt.
/// Neither the header value nor the secret is ever logged.
/// </summary>
public sealed class OriginAuthMiddleware
{
    public const string HeaderName = "X-Origin-Auth";
    public const string ConfigKey = "ORIGIN_SHARED_SECRET";

    private readonly RequestDelegate _next;
    private readonly byte[]? _secret;

    public OriginAuthMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        var secret = configuration[ConfigKey];
        _secret = string.IsNullOrEmpty(secret) ? null : Encoding.UTF8.GetBytes(secret);
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (_secret is null || IsExempt(context.Request.Path))
            return _next(context);

        var provided = context.Request.Headers[HeaderName];
        if (provided.Count == 1 && Matches(provided[0]))
            return _next(context);

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentLength = 0;
        return Task.CompletedTask;
    }

    private static bool IsExempt(PathString path) =>
        path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);

    private bool Matches(string? value)
    {
        if (value is null || _secret is null)
            return false;

        var provided = Encoding.UTF8.GetBytes(value);
        // FixedTimeEquals requires equal lengths; compare the secret against itself so the timing
        // does not reveal the secret length, then reject the mismatch.
        if (provided.Length != _secret.Length)
        {
            CryptographicOperations.FixedTimeEquals(_secret, _secret);
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(provided, _secret);
    }
}
