namespace ASideNote.Application.Interfaces;

/// <summary>Set-based refresh-token updates (single conditional UPDATE statements) used for rotation and reuse detection.</summary>
public interface IRefreshTokenStore
{
    /// <summary>Atomically revokes the token only if it is still active. Returns true if this caller won (exactly 1 row updated).</summary>
    Task<bool> TryRevokeForRotationAsync(Guid tokenId, string newTokenHash, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>Links the rotated token to its replacement.</summary>
    Task SetReplacedByAsync(Guid tokenId, Guid replacedByTokenId, CancellationToken cancellationToken = default);

    /// <summary>Revokes every still-active token in the user's family with the given reason. Always scoped to <paramref name="userId"/>.</summary>
    Task RevokeFamilyAsync(Guid userId, Guid familyId, string reason, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Legacy tokens (FamilyId == Guid.Empty, issued before token families existed): revokes every still-active
    /// legacy token of this user, plus every token descended from one of them through ReplacedByTokenId
    /// (rotation moves a legacy token into a fresh family, so descendants live in other families).
    /// </summary>
    Task RevokeLegacyTokensAsync(Guid userId, string reason, DateTime now, CancellationToken cancellationToken = default);
}
