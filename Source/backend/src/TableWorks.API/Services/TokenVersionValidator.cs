using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ASideNote.Application.Services;
using ASideNote.Infrastructure.Data;

namespace ASideNote.API.Services;

/// <summary>
/// Rejects access tokens whose "tv" claim doesn't match the user's current Users.TokenVersion (bumped on password
/// change, role change, deactivation and delete), or whose user is deleted or inactive. Runs from JwtBearer
/// OnTokenValidated, which covers REST calls and SignalR hub negotiate/connect (token from the query string).
/// The current version is cached per user for <see cref="CacheDuration"/>, so a revocation takes effect within that window.
/// </summary>
public sealed class TokenVersionValidator
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(15);
    private const string CachePrefix = "token-version:";

    public static string CacheKey(Guid userId) => CachePrefix + userId;

    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;

    public TokenVersionValidator(AppDbContext db, IMemoryCache cache)
    {
        _db = db;
        _cache = cache;
    }

    /// <summary>True if the principal's token is still current.</summary>
    public async Task<bool> IsCurrentAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        var sub = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        if (!Guid.TryParse(sub, out var userId))
            return false;

        // Tokens issued before this claim existed carry no "tv"; treat them as version 0 (they expire within 60 minutes).
        var tvRaw = principal.FindFirstValue(TokenService.TokenVersionClaim);
        var tokenVersion = 0;
        if (tvRaw is not null && !int.TryParse(tvRaw, NumberStyles.None, CultureInfo.InvariantCulture, out tokenVersion))
            return false;

        var current = await _cache.GetOrCreateAsync(CacheKey(userId), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheDuration;
            // The soft-delete query filter hides deleted users, so they come back null.
            var row = await _db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.TokenVersion, u.IsActive })
                .FirstOrDefaultAsync(cancellationToken);
            return row is null || !row.IsActive ? (int?)null : row.TokenVersion;
        });

        return current is not null && current.Value == tokenVersion;
    }
}
