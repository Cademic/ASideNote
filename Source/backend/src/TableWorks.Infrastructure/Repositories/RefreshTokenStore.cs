using Microsoft.EntityFrameworkCore;
using ASideNote.Application.Interfaces;
using ASideNote.Infrastructure.Data;

namespace ASideNote.Infrastructure.Repositories;

public sealed class RefreshTokenStore : IRefreshTokenStore
{
    private const string RevokedReasonRotated = "rotated";

    private readonly AppDbContext _dbContext;

    public RefreshTokenStore(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<bool> TryRevokeForRotationAsync(Guid tokenId, string newTokenHash, DateTime now, CancellationToken cancellationToken = default)
    {
        if (!_dbContext.Database.IsRelational())
        {
            // InMemory (tests): no ExecuteUpdate; emulate the conditional update.
            var token = await _dbContext.RefreshTokens.FirstOrDefaultAsync(rt => rt.Id == tokenId && rt.RevokedAt == null, cancellationToken);
            if (token is null) return false;
            token.RevokedAt = now;
            token.RevokedReason = RevokedReasonRotated;
            token.ReplacedByTokenHash = newTokenHash;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }

        var affected = await _dbContext.RefreshTokens
            .Where(rt => rt.Id == tokenId && rt.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(rt => rt.RevokedAt, now)
                .SetProperty(rt => rt.RevokedReason, RevokedReasonRotated)
                .SetProperty(rt => rt.ReplacedByTokenHash, newTokenHash), cancellationToken);
        return affected == 1;
    }

    public async Task SetReplacedByAsync(Guid tokenId, Guid replacedByTokenId, CancellationToken cancellationToken = default)
    {
        if (!_dbContext.Database.IsRelational())
        {
            var token = await _dbContext.RefreshTokens.FirstOrDefaultAsync(rt => rt.Id == tokenId, cancellationToken);
            if (token is null) return;
            token.ReplacedByTokenId = replacedByTokenId;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        await _dbContext.RefreshTokens
            .Where(rt => rt.Id == tokenId)
            .ExecuteUpdateAsync(s => s.SetProperty(rt => rt.ReplacedByTokenId, (Guid?)replacedByTokenId), cancellationToken);
    }

    public async Task RevokeFamilyAsync(Guid familyId, string reason, DateTime now, CancellationToken cancellationToken = default)
    {
        if (!_dbContext.Database.IsRelational())
        {
            var tokens = await _dbContext.RefreshTokens.Where(rt => rt.FamilyId == familyId && rt.RevokedAt == null).ToListAsync(cancellationToken);
            foreach (var t in tokens) { t.RevokedAt = now; t.RevokedReason = reason; }
            await _dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        await _dbContext.RefreshTokens
            .Where(rt => rt.FamilyId == familyId && rt.RevokedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(rt => rt.RevokedAt, now)
                .SetProperty(rt => rt.RevokedReason, reason), cancellationToken);
    }
}
