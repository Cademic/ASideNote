using Moq;
using System.Security.Claims;
using Microsoft.Extensions.Caching.Memory;
using ASideNote.API.Services;
using ASideNote.Application.Services;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Repositories;
using ASideNote.Infrastructure.Services;
using Xunit;

namespace ASideNote.Tests;

public sealed class Wave2Tests
{
    private static ClaimsPrincipal Principal(Guid userId, string? tv) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }
            .Concat(tv is null ? Array.Empty<Claim>() : new[] { new Claim(TokenService.TokenVersionClaim, tv) }), "test"));

    // ---------------- #17 ----------------
    [Fact]
    public async Task TokenVersion_MatchPasses_MismatchFails_MissingClaimIsZero_DeletedOrInactiveFails()
    {
        var db = TestSupport.NewDb();
        var u = TestSupport.NewUser();
        u.TokenVersion = 2;
        var v0 = TestSupport.NewUser();
        var inactive = TestSupport.NewUser();
        inactive.IsActive = false;
        var deleted = TestSupport.NewUser();
        deleted.DeletedAt = DateTime.UtcNow;
        db.Users.AddRange(u, v0, inactive, deleted);
        db.SaveChanges();
        var validator = new TokenVersionValidator(db, new MemoryCache(new MemoryCacheOptions()));

        Assert.True(await validator.IsCurrentAsync(Principal(u.Id, "2")));
        Assert.False(await validator.IsCurrentAsync(Principal(u.Id, "1")));
        Assert.False(await validator.IsCurrentAsync(Principal(u.Id, "x")));
        Assert.True(await validator.IsCurrentAsync(Principal(v0.Id, null)));
        Assert.False(await validator.IsCurrentAsync(Principal(inactive.Id, "0")));
        Assert.False(await validator.IsCurrentAsync(Principal(deleted.Id, "0")));
        Assert.False(await validator.IsCurrentAsync(Principal(Guid.NewGuid(), "0")));
    }

    // ---------------- #10 ----------------
    [Fact]
    public async Task AdminDelete_IsSoftDelete_RevokesRefreshTokens_BumpsTokenVersion()
    {
        var db = TestSupport.NewDb();
        var u = TestSupport.NewUser("victim@example.com");
        db.Users.Add(u);
        db.RefreshTokens.Add(new RefreshToken { Id = Guid.NewGuid(), UserId = u.Id, TokenHash = "h1", ExpiresAt = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow });
        db.SaveChanges();
        var svc = new AdminService(
            new Repository<User>(db), new Repository<Note>(db), new Repository<AuditLog>(db), new Repository<Project>(db),
            new Repository<Board>(db), new Repository<Notebook>(db), new Repository<CalendarEvent>(db),
            new Repository<FriendRequest>(db), new UnitOfWork(db), new Repository<RefreshToken>(db), Mock.Of<ASideNote.Application.Interfaces.IUserSessionRevoker>());

        await svc.DeleteUserAsync(u.Id);

        var row = db.Users.IgnoreQueryFiltersSingle(u.Id);
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(1, row.TokenVersion);
        Assert.All(db.RefreshTokens.Where(t => t.UserId == u.Id), t => Assert.NotNull(t.RevokedAt));
    }

    // ---------------- #19 ----------------
    [Fact]
    public async Task Storage_RecordUpload_RespectsLimit_AndDecrementNeverBelowZero()
    {
        var db = TestSupport.NewDb();
        var u = TestSupport.NewUser();
        u.StorageLimitBytes = 100;
        u.StorageUsedBytes = 90;
        db.Users.Add(u);
        db.SaveChanges();
        var svc = new UserStorageService(db);

        Assert.True(await svc.RecordUploadAsync(u.Id, "k1", 10));
        Assert.False(await svc.RecordUploadAsync(u.Id, "k2", 1));
        var row = db.Users.Single(x => x.Id == u.Id);
        Assert.Equal(100, row.StorageUsedBytes);
        Assert.Equal(1, row.StorageVersion);
        Assert.False(db.UserStorageItems.Any(i => i.StorageKey == "k2"));

        row.StorageUsedBytes = 3; // drift: item bigger than recorded usage
        db.SaveChanges();
        await svc.RecordDeletionByKeyAsync("k1");
        Assert.Equal(0, db.Users.Single(x => x.Id == u.Id).StorageUsedBytes);
        Assert.False(db.UserStorageItems.Any(i => i.StorageKey == "k1"));
    }
}

internal static class Wave2TestExtensions
{
    public static User IgnoreQueryFiltersSingle(this Microsoft.EntityFrameworkCore.DbSet<User> users, Guid id) =>
        Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(users).Single(x => x.Id == id);
}
