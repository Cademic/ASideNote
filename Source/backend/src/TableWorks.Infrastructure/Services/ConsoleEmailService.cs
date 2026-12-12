using Microsoft.Extensions.Logging;
using ASideNote.Application.Interfaces;

namespace ASideNote.Infrastructure.Services;

/// <summary>
/// Fallback used when Resend isn't configured: records that a verification email would have been sent,
/// without sending it. The verification URL carries a single-use token, so neither the URL nor the token
/// is ever logged; to verify locally, configure Resend or mark the user verified in a local database.
/// </summary>
public sealed class ConsoleEmailService : IEmailService
{
    private readonly ILogger<ConsoleEmailService> _logger;

    public ConsoleEmailService(ILogger<ConsoleEmailService> logger)
    {
        _logger = logger;
    }

    public Task SendVerificationEmailAsync(string toEmail, string username, string verificationUrl, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "[DEV EMAIL] Verification email for user {Username} not sent (no email provider configured); link withheld from logs.",
            username);

        return Task.CompletedTask;
    }
}
