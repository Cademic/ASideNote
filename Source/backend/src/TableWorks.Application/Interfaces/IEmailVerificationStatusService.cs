namespace ASideNote.Application.Interfaces;

public enum EmailVerificationStatus
{
    Verified,
    Unverified,
    UserNotFound
}

/// <summary>
/// Cached lookup of whether a user's email address is verified. Used by the global
/// RequireVerifiedEmailFilter and the SignalR hubs so they never query EF directly.
/// </summary>
public interface IEmailVerificationStatusService
{
    Task<EmailVerificationStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Drop any cached status for the user (call after verifying, or after an email change resets verification).</summary>
    void Invalidate(Guid userId);
}
