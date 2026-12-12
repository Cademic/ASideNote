namespace ASideNote.Application.Interfaces;

/// <summary>Set-based updates for email verification tokens.</summary>
public interface IEmailVerificationTokenStore
{
    /// <summary>
    /// Consumes the token with one conditional UPDATE (WHERE Id = id AND ConsumedAt IS NULL).
    /// Returns true only if this caller consumed it (exactly 1 row affected).
    /// </summary>
    Task<bool> TryConsumeAsync(Guid tokenId, DateTime now, CancellationToken cancellationToken = default);
}
