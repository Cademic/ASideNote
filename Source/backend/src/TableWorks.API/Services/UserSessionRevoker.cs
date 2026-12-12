using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ASideNote.Application.Interfaces;
using ASideNote.Infrastructure.Data;

namespace ASideNote.API.Services;

public sealed class UserSessionRevoker : IUserSessionRevoker
{
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly HubConnectionRegistry _registry;
    private readonly ILogger<UserSessionRevoker> _logger;

    public UserSessionRevoker(AppDbContext db, IMemoryCache cache, HubConnectionRegistry registry, ILogger<UserSessionRevoker> logger)
    {
        _db = db;
        _cache = cache;
        _registry = registry;
        _logger = logger;
    }

    public async Task RevokeUserSessionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        _cache.Remove(TokenVersionValidator.CacheKey(userId));

        // Read the committed version (deleted users included) so connections opened with an older token are aborted.
        var current = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => (int?)u.TokenVersion)
            .FirstOrDefaultAsync(cancellationToken);
        if (current is null)
            return;

        var aborted = _registry.AbortStaleConnections(userId, current.Value);
        if (aborted > 0)
            _logger.LogInformation("Aborted {Count} SignalR connection(s) for user {UserId} after a token version change", aborted, userId);
    }
}
