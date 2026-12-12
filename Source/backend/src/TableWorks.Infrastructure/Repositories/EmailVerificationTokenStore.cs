using Microsoft.EntityFrameworkCore;
using ASideNote.Application.Interfaces;
using ASideNote.Infrastructure.Data;

namespace ASideNote.Infrastructure.Repositories;

public sealed class EmailVerificationTokenStore : IEmailVerificationTokenStore
{
    private readonly AppDbContext _dbContext;

    public EmailVerificationTokenStore(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<bool> TryConsumeAsync(Guid tokenId, DateTime now, CancellationToken cancellationToken = default)
    {
        if (!_dbContext.Database.IsRelational())
        {
            // InMemory (tests): no ExecuteUpdate; emulate the conditional update.
            var token = await _dbContext.EmailVerificationTokens
                .FirstOrDefaultAsync(t => t.Id == tokenId && t.ConsumedAt == null, cancellationToken);
            if (token is null) return false;
            token.ConsumedAt = now;
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }

        var affected = await _dbContext.EmailVerificationTokens
            .Where(t => t.Id == tokenId && t.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ConsumedAt, (DateTime?)now), cancellationToken);
        return affected == 1;
    }
}
