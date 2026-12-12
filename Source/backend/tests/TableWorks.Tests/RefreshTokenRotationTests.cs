using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ASideNote.Application.DTOs.Auth;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Services;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Data;
using ASideNote.Infrastructure.Repositories;
using Xunit;

namespace ASideNote.Tests;

public sealed class RefreshTokenRotationTests
{
    private static (AuthService Service, AppDbContext Db, User User, Guid FamilyId) Create()
    {
        var db = TestSupport.NewDb();
        var user = TestSupport.NewUser();
        db.Users.Add(user);
        db.SaveChanges();

        var tokens = new Mock<ITokenService>();
        tokens.Setup(t => t.GenerateRefreshToken()).Returns(() => "raw-" + Guid.NewGuid().ToString("N"));
        tokens.Setup(t => t.HashRefreshToken(It.IsAny<string>())).Returns((string raw) => "hash:" + raw);
        tokens.Setup(t => t.GenerateAccessToken(It.IsAny<User>())).Returns("access-token");
        tokens.SetupGet(t => t.AccessTokenExpirationMinutes).Returns(60);

        var service = new AuthService(
            new Repository<User>(db),
            new Repository<RefreshToken>(db),
            new Repository<EmailVerificationToken>(db),
            new Repository<ExternalLogin>(db),
            new UnitOfWork(db),
            Mock.Of<IPasswordHasher>(),
            tokens.Object,
            Mock.Of<IEmailVerificationSender>(),
            Mock.Of<IDbExceptionClassifier>(),
            new RefreshTokenStore(db),
            NullLogger<AuthService>.Instance,
            Mock.Of<IUserService>(),
            Mock.Of<IEmailVerificationStatusService>(),
            new EmailVerificationTokenStore(db));

        var familyId = Guid.NewGuid();
        return (service, db, user, familyId);
    }

    private static RefreshToken Seed(AppDbContext db, Guid userId, Guid familyId, string raw)
    {
        var token = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = "hash:" + raw,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7)
        };
        db.RefreshTokens.Add(token);
        db.SaveChanges();
        return token;
    }

    [Fact]
    public async Task Refresh_NormalRotation_KeepsFamily_LinksReplacement_AndMarksRotated()
    {
        var (service, db, user, family) = Create();
        var first = Seed(db, user.Id, family, "one");

        var result = await service.RefreshAsync(new RefreshRequest { RefreshToken = "one" });

        Assert.Equal("access-token", result.Token);
        Assert.NotEqual("one", result.RefreshToken);

        var old = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == first.Id);
        var replacement = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == "hash:" + result.RefreshToken);

        Assert.NotNull(old.RevokedAt);
        Assert.Equal("rotated", old.RevokedReason);
        Assert.Equal(replacement.Id, old.ReplacedByTokenId);
        Assert.Equal(replacement.TokenHash, old.ReplacedByTokenHash);
        Assert.Equal(family, replacement.FamilyId);
        Assert.Null(replacement.RevokedAt);
        Assert.Equal(user.Id, replacement.UserId);
    }

    [Fact]
    public async Task Refresh_ReusingRotatedToken_RevokesWholeFamily_WithReuseDetected_And401()
    {
        var (service, db, user, family) = Create();
        Seed(db, user.Id, family, "one");
        var otherFamily = Seed(db, user.Id, Guid.NewGuid(), "unrelated");

        var rotated = await service.RefreshAsync(new RefreshRequest { RefreshToken = "one" });

        // Attacker (or a stale client) presents the old token again.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = "one" }));

        var familyTokens = await db.RefreshTokens.AsNoTracking().Where(t => t.FamilyId == family).ToListAsync();
        Assert.Equal(2, familyTokens.Count);
        Assert.All(familyTokens, t => Assert.NotNull(t.RevokedAt));

        var newest = familyTokens.Single(t => t.TokenHash == "hash:" + rotated.RefreshToken);
        Assert.Equal("reuse_detected", newest.RevokedReason);
        Assert.Equal("rotated", familyTokens.Single(t => t.TokenHash == "hash:one").RevokedReason);

        // The replacement token is now dead too.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = rotated.RefreshToken }));

        // Other sessions (other families) are untouched.
        var untouched = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == otherFamily.Id);
        Assert.Null(untouched.RevokedAt);
    }

    [Fact]
    public async Task Refresh_UnknownToken_Throws401_WithoutTouchingFamilies()
    {
        var (service, db, user, family) = Create();
        var seeded = Seed(db, user.Id, family, "one");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = "nope" }));

        Assert.Null((await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == seeded.Id)).RevokedAt);
    }

    [Fact]
    public async Task Refresh_ExpiredToken_Throws401()
    {
        var (service, db, user, family) = Create();
        var seeded = Seed(db, user.Id, family, "old");
        seeded.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        db.SaveChanges();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = "old" }));
    }

    [Fact]
    public async Task Logout_RevokesActiveTokens_WithLogoutReason()
    {
        var (service, db, user, family) = Create();
        Seed(db, user.Id, family, "a");
        Seed(db, user.Id, Guid.NewGuid(), "b");

        await service.LogoutAsync(user.Id);

        var tokens = await db.RefreshTokens.AsNoTracking().ToListAsync();
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t =>
        {
            Assert.NotNull(t.RevokedAt);
            Assert.Equal("logout", t.RevokedReason);
        });
    }

    private static User AddUser(AppDbContext db)
    {
        var user = TestSupport.NewUser();
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    [Fact]
    public async Task Refresh_RotatingLegacyToken_StartsFreshFamily_WithNonEmptyFamilyId()
    {
        var (service, db, user, _) = Create();
        var legacy = Seed(db, user.Id, Guid.Empty, "legacy");

        var result = await service.RefreshAsync(new RefreshRequest { RefreshToken = "legacy" });

        var old = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == legacy.Id);
        var replacement = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == "hash:" + result.RefreshToken);
        Assert.Equal("rotated", old.RevokedReason);
        Assert.Equal(replacement.Id, old.ReplacedByTokenId);
        Assert.NotEqual(Guid.Empty, replacement.FamilyId);
        Assert.Equal(replacement.Id, replacement.FamilyId);
    }

    [Fact]
    public async Task Refresh_ReusingLegacyToken_RevokesOnlyThatUsersLegacyTokensAndDescendants()
    {
        var (service, db, userA, familyA) = Create();
        var userB = AddUser(db);
        var legacyA1 = Seed(db, userA.Id, Guid.Empty, "a-legacy-1");
        var legacyA2 = Seed(db, userA.Id, Guid.Empty, "a-legacy-2");
        var legacyB = Seed(db, userB.Id, Guid.Empty, "b-legacy");
        var normalA = Seed(db, userA.Id, familyA, "a-normal");

        // A rotates one legacy token into a fresh family, then rotates again inside that family.
        var r1 = await service.RefreshAsync(new RefreshRequest { RefreshToken = "a-legacy-1" });
        var r2 = await service.RefreshAsync(new RefreshRequest { RefreshToken = r1.RefreshToken });

        // The old legacy token is presented again.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = "a-legacy-1" }));

        var all = await db.RefreshTokens.AsNoTracking().ToListAsync();
        RefreshToken ById(Guid id) => all.Single(t => t.Id == id);
        RefreshToken ByRaw(string raw) => all.Single(t => t.TokenHash == "hash:" + raw);

        Assert.NotNull(ById(legacyA1.Id).RevokedAt);
        Assert.Equal("reuse_detected", ById(legacyA2.Id).RevokedReason);
        // Descendants of the reused legacy token are revoked even though they moved to a fresh family.
        // r1 was already revoked by its own rotation, so it keeps "rotated"; what matters is that it is revoked.
        Assert.NotNull(ByRaw(r1.RefreshToken).RevokedAt);
        Assert.Equal("rotated", ByRaw(r1.RefreshToken).RevokedReason);
        Assert.Equal("reuse_detected", ByRaw(r2.RefreshToken).RevokedReason);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = r2.RefreshToken }));

        // Another user's legacy tokens and A's unrelated normal family are untouched.
        Assert.Null(ById(legacyB.Id).RevokedAt);
        Assert.Null(ById(normalA.Id).RevokedAt);
    }

    [Fact]
    public async Task Refresh_NormalFamilyReuse_RevokesOnlyThatUsersFamily()
    {
        var (service, db, userA, familyA) = Create();
        var userB = AddUser(db);
        Seed(db, userA.Id, familyA, "a-1");
        // Same FamilyId value on another user must not be touched (defense in depth).
        var sameFamilyB = Seed(db, userB.Id, familyA, "b-same-family");
        var legacyB = Seed(db, userB.Id, Guid.Empty, "b-legacy");

        var rotated = await service.RefreshAsync(new RefreshRequest { RefreshToken = "a-1" });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RefreshAsync(new RefreshRequest { RefreshToken = "a-1" }));

        var familyTokensA = await db.RefreshTokens.AsNoTracking().Where(t => t.UserId == userA.Id && t.FamilyId == familyA).ToListAsync();
        Assert.Equal(2, familyTokensA.Count);
        Assert.All(familyTokensA, t => Assert.NotNull(t.RevokedAt));
        Assert.Equal("reuse_detected", familyTokensA.Single(t => t.TokenHash == "hash:" + rotated.RefreshToken).RevokedReason);

        Assert.Null((await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == sameFamilyB.Id)).RevokedAt);
        Assert.Null((await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == legacyB.Id)).RevokedAt);
    }
}