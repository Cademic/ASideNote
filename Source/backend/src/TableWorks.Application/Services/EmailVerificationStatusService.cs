using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ASideNote.Application.Interfaces;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class EmailVerificationStatusService : IEmailVerificationStatusService
{
    // Verified is the steady state, so cache it longer. Unverified/not-found results are cached
    // briefly to bound DB load; VerifyEmailAsync invalidates explicitly so verification takes effect at once.
    private static readonly TimeSpan VerifiedTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan NotVerifiedTtl = TimeSpan.FromSeconds(15);

    private readonly IRepository<User> _userRepo;
    private readonly IMemoryCache _cache;

    public EmailVerificationStatusService(IRepository<User> userRepo, IMemoryCache cache)
    {
        _userRepo = userRepo;
        _cache = cache;
    }

    public async Task<EmailVerificationStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
            return EmailVerificationStatus.UserNotFound;

        var key = CacheKey(userId);
        if (_cache.TryGetValue(key, out EmailVerificationStatus cached))
            return cached;

        var verified = await _userRepo.Query()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => (bool?)u.IsEmailVerified)
            .FirstOrDefaultAsync(cancellationToken);

        var status = verified switch
        {
            null => EmailVerificationStatus.UserNotFound,
            true => EmailVerificationStatus.Verified,
            false => EmailVerificationStatus.Unverified
        };

        _cache.Set(key, status, status == EmailVerificationStatus.Verified ? VerifiedTtl : NotVerifiedTtl);
        return status;
    }

    public void Invalidate(Guid userId) => _cache.Remove(CacheKey(userId));

    private static string CacheKey(Guid userId) => $"email-verified:{userId:N}";
}
