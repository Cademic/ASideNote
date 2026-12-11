namespace ASideNote.Application.Interfaces;

/// <summary>Set-based refresh-token updates (single conditional UPDATE statements) used for rotation and reuse detection.</summary>
public interface IRefreshTokenStore
{
    /// <summary>Atomically revokes the token only if it is still active. Returns true if this caller won (exactly 1 row updated).</summary>
    Task<bool> TryRevokeForRotationAsync(Guid tokenId, string newTokenHash, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>Links the rotated token to its replacement.</summary>
    Task SetReplacedByAsync(Guid tokenId, Guid replacedByTokenId, CancellationToken cancellationToken = default);

    /// <summary>Revokes every still-active token in the family with the given reason.</summary>
    Task RevokeFamilyAsync(Guid familyId, string reason, DateTime now, CancellationToken cancellationToken = default);
}
