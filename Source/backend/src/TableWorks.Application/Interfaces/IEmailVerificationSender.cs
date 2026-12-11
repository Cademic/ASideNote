using ASideNote.Core.Entities;

namespace ASideNote.Application.Interfaces;

/// <summary>
/// Issues email-verification tokens and sends the verification email. Shared by registration,
/// resend-verification (AuthService) and email change (UserService).
/// </summary>
public interface IEmailVerificationSender
{
    /// <summary>Creates a new 24h verification token for the user's current email, saves it, and emails the link. Email failures are logged, not thrown.</summary>
    Task SendVerificationAsync(User user, CancellationToken cancellationToken = default);

    /// <summary>Marks every unconsumed verification token for the user as consumed (tracked change; saved by the caller's next SaveChanges).</summary>
    Task InvalidateOutstandingTokensAsync(Guid userId, CancellationToken cancellationToken = default);
}
