using Microsoft.EntityFrameworkCore;
using ASideNote.Core.Interfaces;
using ASideNote.Infrastructure.Data;

namespace ASideNote.Infrastructure.Repositories;

public sealed class UnitOfWork : IUnitOfWork
{
    private readonly AppDbContext _dbContext;

    public UnitOfWork(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Count > 0 && ex.Entries.All(e => e.Entity is ASideNote.Core.Entities.User))
        {
            // Users.StorageVersion is a concurrency token bumped by quota updates (ExecuteUpdate). A tracked User
            // save that raced one of them is retried once with the fresh storage values; its own changes are kept.
            foreach (var entry in ex.Entries)
            {
                var dbValues = await entry.GetDatabaseValuesAsync(cancellationToken);
                if (dbValues is null)
                    throw; // row is gone
                foreach (var name in new[] { nameof(ASideNote.Core.Entities.User.StorageVersion), nameof(ASideNote.Core.Entities.User.StorageUsedBytes) })
                {
                    var prop = entry.Property(name);
                    prop.OriginalValue = dbValues[name];
                    prop.CurrentValue = dbValues[name];
                    prop.IsModified = false;
                }
            }
            return await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        // InMemory (tests) has no transactions; run the operation directly.
        if (!_dbContext.Database.IsRelational())
            return await operation(cancellationToken);

        var strategy = _dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            var result = await operation(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }
}
