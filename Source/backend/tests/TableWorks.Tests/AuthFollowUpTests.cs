using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ASideNote.API.Services;
using ASideNote.Application.DTOs.Admin;
using ASideNote.Application.DTOs.Users;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Services;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Repositories;
using ASideNote.Infrastructure.Services;
using Xunit;

namespace ASideNote.Tests;

public sealed class AuthFollowUpTests
{
    // ---------------- sanitizer: text-align / font-family / font-size ----------------
    [Theory]
    // TipTap output survives
    [InlineData("<p style=\"text-align: center\">c</p>", "<p style=\"text-align: center\">c</p>")]
    [InlineData("<p style=\"text-align: justify\">j</p>", "<p style=\"text-align: justify\">j</p>")]
    [InlineData("<p><span style=\"font-family: Comic Sans MS\">f</span></p>", "<p><span style=\"font-family: Comic Sans MS\">f</span></p>")]
    [InlineData("<p><span style=\"font-size: 24px\">s</span></p>", "<p><span style=\"font-size: 24px\">s</span></p>")]
    [InlineData("<p><span style=\"font-size: 8px\">s</span></p>", "<p><span style=\"font-size: 8px\">s</span></p>")]
    [InlineData("<p><span style=\"color: rgba(255, 0, 0, 1); font-size: 20px\">s</span></p>", "<p><span style=\"color: rgba(255, 0, 0, 1); font-size: 20px\">s</span></p>")]
    // bad values are stripped (the style attribute goes away when nothing valid remains)
    [InlineData("<p style=\"text-align: expression(alert(1))\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"text-align: start\">x</p>", "<p>x</p>")]
    [InlineData("<p><span style=\"font-family: url(https://evil.example/f.woff)\">x</span></p>", "<p><span>x</span></p>")]
    [InlineData("<p><span style=\"font-family: Arial; behavior: url(x.htc)\">x</span></p>", "<p><span style=\"font-family: Arial\">x</span></p>")]
    [InlineData("<p><span style=\"font-size: 99999px\">x</span></p>", "<p><span>x</span></p>")]
    [InlineData("<p><span style=\"font-size: 4px\">x</span></p>", "<p><span>x</span></p>")]
    [InlineData("<p><span style=\"font-size: 2vw\">x</span></p>", "<p><span>x</span></p>")]
    [InlineData("<p><span style=\"font-size: calc(100px)\">x</span></p>", "<p><span>x</span></p>")]
    [InlineData("<p style=\"position: fixed\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"position: fixed; text-align: right\">x</p>", "<p style=\"text-align: right\">x</p>")]
    public void Sanitizer_StyleProperties(string input, string expected)
    {
        Assert.Equal(expected, new RichTextSanitizer().Sanitize(input));
    }

    [Theory]
    [InlineData("left", true)]
    [InlineData("RIGHT", true)]
    [InlineData("expression(alert(1))", false)]
    public void FilterStyle_TextAlign(string value, bool kept) =>
        Assert.Equal(kept, RichTextSanitizer.FilterStyleDeclarations($"text-align: {value}").Length > 0);

    [Theory]
    [InlineData("Arial", true)]
    [InlineData("\"Times New Roman\", serif", true)]
    [InlineData("'Courier New'", true)]
    [InlineData("url(https://evil.example/f)", false)]
    [InlineData("Arial!important", false)]
    [InlineData("var(--x)", false)]
    [InlineData("a\\62 c", false)]
    public void FilterStyle_FontFamily(string value, bool kept) =>
        Assert.Equal(kept, RichTextSanitizer.FilterStyleDeclarations($"font-family: {value}").Length > 0);

    [Theory]
    [InlineData("24px", true)]
    [InlineData("1.5em", true)]
    [InlineData("0.5em", true)]
    [InlineData("6em", true)]
    [InlineData("1.5rem", false)]
    [InlineData("150%", false)]
    [InlineData("0.25em", false)]
    [InlineData("7em", false)]
    [InlineData("99999px", false)]
    [InlineData("7px", false)]
    [InlineData("10em", false)]
    [InlineData("24", false)]
    public void FilterStyle_FontSize(string value, bool kept) =>
        Assert.Equal(kept, RichTextSanitizer.FilterStyleDeclarations($"font-size: {value}").Length > 0);

    // ---------------- hub connection registry ----------------
    [Fact]
    public void Registry_AbortsOnlyStaleConnectionsOfThatUser()
    {
        var reg = new HubConnectionRegistry();
        var user = Guid.NewGuid();
        var other = Guid.NewGuid();
        var aborted = new List<string>();
        reg.Register("a", user, 0, () => aborted.Add("a"));
        reg.Register("b", user, 1, () => aborted.Add("b")); // reconnected with the new token
        reg.Register("c", other, 0, () => aborted.Add("c"));

        Assert.Equal(1, reg.AbortStaleConnections(user, 1));
        Assert.Equal(new[] { "a" }, aborted);
        Assert.Equal(1, reg.CountForUser(user));

        reg.Unregister("b");
        Assert.Equal(0, reg.CountForUser(user));
    }

    [Fact]
    public async Task Revoker_RemovesCachedTokenVersion_AndAbortsStaleConnections()
    {
        var db = TestSupport.NewDb();
        var user = TestSupport.NewUser();
        db.Users.Add(user);
        db.SaveChanges();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var validator = new TokenVersionValidator(db, cache);
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]
        {
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, user.Id.ToString()),
            new System.Security.Claims.Claim(TokenService.TokenVersionClaim, "0")
        }, "t"));
        Assert.True(await validator.IsCurrentAsync(principal)); // cached version 0

        var tracked = await db.Users.SingleAsync(u => u.Id == user.Id);
        tracked.TokenVersion = 1;
        await db.SaveChangesAsync();
        Assert.True(await validator.IsCurrentAsync(principal)); // still cached: stale for up to 15s

        var reg = new HubConnectionRegistry();
        var aborted = false;
        reg.Register("conn", user.Id, 0, () => aborted = true);
        await new UserSessionRevoker(db, cache, reg, NullLogger<UserSessionRevoker>.Instance).RevokeUserSessionsAsync(user.Id);

        Assert.False(await validator.IsCurrentAsync(principal));
        Assert.True(aborted);
    }

    [Fact]
    public async Task Revoker_WorksForSoftDeletedUsers()
    {
        var db = TestSupport.NewDb();
        var user = TestSupport.NewUser();
        user.DeletedAt = DateTime.UtcNow;
        user.TokenVersion = 1;
        db.Users.Add(user);
        db.SaveChanges();
        var reg = new HubConnectionRegistry();
        var aborted = false;
        reg.Register("conn", user.Id, 0, () => aborted = true);
        await new UserSessionRevoker(db, new MemoryCache(new MemoryCacheOptions()), reg, NullLogger<UserSessionRevoker>.Instance).RevokeUserSessionsAsync(user.Id);
        Assert.True(aborted);
    }

    // ---------------- bump sites call the revoker ----------------
    [Fact]
    public async Task AdminBumpSites_CallRevoker_OnlyWhenBumped()
    {
        var db = TestSupport.NewDb();
        var u = TestSupport.NewUser("t@example.com");
        db.Users.Add(u);
        db.SaveChanges();
        var revoker = new Mock<IUserSessionRevoker>();
        var svc = new AdminService(
            new Repository<User>(db), new Repository<Note>(db), new Repository<AuditLog>(db), new Repository<Project>(db),
            new Repository<Board>(db), new Repository<Notebook>(db), new Repository<CalendarEvent>(db),
            new Repository<FriendRequest>(db), new UnitOfWork(db), new Repository<RefreshToken>(db), revoker.Object);

        await svc.UpdateUserStatusAsync(u.Id, new UpdateUserStatusRequest { IsActive = true });
        revoker.Verify(r => r.RevokeUserSessionsAsync(u.Id, It.IsAny<CancellationToken>()), Times.Never);

        await svc.UpdateUserStatusAsync(u.Id, new UpdateUserStatusRequest { IsActive = false });
        await svc.UpdateUserRoleAsync(u.Id, new UpdateUserRoleRequest { Role = "Admin" });
        // Admin accounts can't be deleted, and the last admin can't be demoted: delete a separate user.
        var victim = TestSupport.NewUser("victim2@example.com");
        db.Users.Add(victim);
        db.SaveChanges();
        await svc.DeleteUserAsync(victim.Id);
        revoker.Verify(r => r.RevokeUserSessionsAsync(u.Id, It.IsAny<CancellationToken>()), Times.Exactly(2));
        revoker.Verify(r => r.RevokeUserSessionsAsync(victim.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PasswordChangeAndAccountDelete_CallRevoker()
    {
        var db = TestSupport.NewDb();
        var u = TestSupport.NewUser("p@example.com", passwordHash: "hash");
        db.Users.Add(u);
        db.SaveChanges();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>())).Returns(true);
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("new-hash");
        var revoker = new Mock<IUserSessionRevoker>();
        var svc = new UserService(
            new Repository<User>(db), new Repository<UserPreferences>(db), new Repository<RefreshToken>(db),
            new Repository<FriendRequest>(db), new UnitOfWork(db), hasher.Object, Mock.Of<IConfiguration>(),
            Mock.Of<IEmailVerificationSender>(), Mock.Of<IEmailVerificationStatusService>(), Mock.Of<IDbExceptionClassifier>(),
            revoker.Object);

        await svc.ChangePasswordAsync(u.Id, new ChangePasswordRequest { CurrentPassword = "old", NewPassword = "NewPassw0rd!" });
        await svc.DeleteAccountAsync(u.Id, "NewPassw0rd!");
        revoker.Verify(r => r.RevokeUserSessionsAsync(u.Id, It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Equal(2, db.Users.IgnoreQueryFilters().Single(x => x.Id == u.Id).TokenVersion);
    }
}
