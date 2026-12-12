using ASideNote.API.Services;

namespace ASideNote.API.Middleware;

/// <summary>
/// Logs, once per process on the first request, the raw CF-Connecting-IP and X-Forwarded-For headers, the
/// socket remote IP and the resolved client IP, to confirm the proxy chain in production. No other headers
/// (never cookies or Authorization) are logged.
/// </summary>
public sealed class ClientIpDiagnosticsMiddleware
{
    private static int _logged;
    private readonly RequestDelegate _next;
    private readonly ILogger<ClientIpDiagnosticsMiddleware> _logger;

    public ClientIpDiagnosticsMiddleware(RequestDelegate next, ILogger<ClientIpDiagnosticsMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public Task InvokeAsync(HttpContext context)
    {
        if (Interlocked.Exchange(ref _logged, 1) == 0)
        {
            _logger.LogInformation(
                "Client IP check (first request): CF-Connecting-IP={CfConnectingIp}, X-Forwarded-For={ForwardedFor}, RemoteIp={RemoteIp}, Resolved={ResolvedIp}",
                context.Request.Headers[ClientIpResolver.CfConnectingIpHeader].ToString(),
                context.Request.Headers[ClientIpResolver.ForwardedForHeader].ToString(),
                context.Connection.RemoteIpAddress?.ToString(),
                ClientIpResolver.Resolve(context));
        }
        return _next(context);
    }
}
