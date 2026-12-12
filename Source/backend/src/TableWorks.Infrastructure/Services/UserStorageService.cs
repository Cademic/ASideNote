using ASideNote.Application.Interfaces;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ASideNote.Infrastructure.Services;

public sealed class UserStorageService : IUserStorageService
{
    private readonly AppDbContext _db;

    public UserStorageService(AppDbContext db)
    {
        _db = db;
    }

    public async Task<bool> CanUploadAsync(Guid userId, long additionalBytes, CancellationToken cancellationToken = default)
    {
        var user = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.StorageUsedBytes, u.StorageLimitBytes })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null)
            return false;
        return user.StorageUsedBytes + additionalBytes <= user.StorageLimitBytes;
    }

    /// <summary>
    /// Reserves quota with one conditional UPDATE (StorageUsedBytes + size <= StorageLimitBytes, StorageVersion += 1),
    /// so concurrent uploads can't overshoot the limit. Returns false (nothing recorded) when over quota.
    /// </summary>
    public async Task<bool> RecordUploadAsync(Guid userId, string storageKey, long sizeBytes, CancellationToken cancellationToken = default)
    {
        if (sizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes));

        if (!await TryAdjustUsageAsync(userId, sizeBytes, cancellationToken))
            return false;

        try
        {
            await _db.UserStorageItems.AddAsync(new UserStorageItem
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                StorageKey = storageKey,
                SizeBytes = sizeBytes,
                CreatedAt = DateTime.UtcNow
            }, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Give the reservation back if the item couldn't be recorded.
            await TryAdjustUsageAsync(userId, -sizeBytes, CancellationToken.None);
            throw;
        }
        return true;
    }

    public async Task RecordDeletionByKeyAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var item = await _db.UserStorageItems
            .FirstOrDefaultAsync(i => i.StorageKey == storageKey, cancellationToken);
        if (item is null)
            return;
        _db.UserStorageItems.Remove(item);
        await _db.SaveChangesAsync(cancellationToken);
        await TryAdjustUsageAsync(item.UserId, -item.SizeBytes, cancellationToken);
    }

    public async Task<(long UsedBytes, long LimitBytes)> GetStorageUsageAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.StorageUsedBytes, u.StorageLimitBytes })
            .FirstOrDefaultAsync(cancellationToken);
        return user is null ? (0, 524_288_000) : (user.StorageUsedBytes, user.StorageLimitBytes);
    }

    /// <summary>
    /// Atomically adds delta to StorageUsedBytes and bumps StorageVersion. Positive deltas only apply while
    /// within the limit; negative deltas clamp at 0. Returns true when a row was updated.
    /// </summary>
    private async Task<bool> TryAdjustUsageAsync(Guid userId, long delta, CancellationToken cancellationToken)
    {
        if (!_db.Database.IsRelational())
        {
            // InMemory (tests): emulate the conditional update.
            var u = await _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
            if (u is null) return false;
            if (delta > 0 && u.StorageUsedBytes + delta > u.StorageLimitBytes) return false;
            u.StorageUsedBytes = Math.Max(0, u.StorageUsedBytes + delta);
            u.StorageVersion++;
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }

        int affected;
        if (delta > 0)
        {
            affected = await _db.Users.IgnoreQueryFilters()
                .Where(u => u.Id == userId && u.StorageUsedBytes + delta <= u.StorageLimitBytes)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.StorageUsedBytes, u => u.StorageUsedBytes + delta)
                    .SetProperty(u => u.StorageVersion, u => u.StorageVersion + 1), cancellationToken);
        }
        else
        {
            var dec = -delta;
            affected = await _db.Users.IgnoreQueryFilters()
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(u => u.StorageUsedBytes, u => u.StorageUsedBytes >= dec ? u.StorageUsedBytes - dec : 0)
                    .SetProperty(u => u.StorageVersion, u => u.StorageVersion + 1), cancellationToken);
        }
        return affected == 1;
    }
}
