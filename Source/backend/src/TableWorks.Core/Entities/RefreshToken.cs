namespace ASideNote.Core.Entities;

public sealed class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    /// <summary>Why the token was revoked (e.g. rotated, logout, reuse_detected).</summary>
    public string? RevokedReason { get; set; }

    public string? ReplacedByTokenHash { get; set; }

    /// <summary>
    /// Rotation family: every token issued from one login shares the first token's Id.
    /// Presenting a revoked token from a family lets the whole family be revoked.
    /// </summary>
    public Guid FamilyId { get; set; }

    /// <summary>The token that replaced this one on rotation.</summary>
    public Guid? ReplacedByTokenId { get; set; }

    public User? User { get; set; }
    public RefreshToken? ReplacedByToken { get; set; }
}
