using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.DTOs.Users;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Services;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Data;
using ASideNote.Infrastructure.Repositories;
using Xunit;

namespace ASideNote.Tests;

public sealed class ChangeEmailTests
{
    private const string Password = "correct-password";

    private sealed record Ctx(
        UserService Service,
        AppDbContext Db,
        Mock<IEmailVerificationSender> Sender,
        Mock<IEmailVerificationStatusService> Status);

    private static Ctx Create()
    {
        var db = TestSupport.NewDb();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.VerifyPassword(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string pw, string hash) => pw == Password && hash == "stored-hash");

        var sender = new Mock<IEmailVerificationSender>();
        var status = new Mock<IEmailVerificationStatusService>();

        var service = new UserService(
            new Repository<User>(db),
            new Repository<UserPreferences>(db),
            new Repository<RefreshToken>(db),
            new Repository<FriendRequest>(db),
            new UnitOfWork(db),
            hasher.Object,
            new ConfigurationBuilder().Build(),
            sender.Object,
            status.Object,
            Mock.Of<IDbExceptionClassifier>(),
            Mock.Of<IUserSessionRevoker>());

        return new Ctx(service, db, sender, status);
    }

    private static User AddUser(AppDbContext db, string email, string? passwordHash = "stored-hash", bool verified = true)
    {
        var user = TestSupport.NewUser(email, passwordHash ?? string.Empty, verified);
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    [Fact]
    public async Task GoogleOnlyAccount_ThrowsPasswordNotSet_BeforeCheckingPassword()
    {
        var c = Create();
        var user = AddUser(c.Db, "g@example.com", passwordHash: null);

        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            c.Service.ChangeEmailAsync(user.Id, new ChangeEmailRequest { NewEmail = "new@example.com", CurrentPassword = "anything" }));

        Assert.Equal("PasswordNotSet", ex.Error);
        Assert.Contains("Google", ex.Message);
    }

    [Fact]
    public async Task WrongPassword_ThrowsInvalidPassword_AndChangesNothing()
    {
        var c = Create();
        var user = AddUser(c.Db, "a@example.com");

        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            c.Service.ChangeEmailAsync(user.Id, new ChangeEmailRequest { NewEmail = "new@example.com", CurrentPassword = "wrong" }));

        Assert.Equal("InvalidPassword", ex.Error);
        Assert.Equal("a@example.com", (await c.Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).Email);
    }

    [Theory]
    [InlineData("a@example.com")]
    [InlineData("  A@EXAMPLE.COM ")]
    public async Task SameEmail_IgnoringCaseAndWhitespace_ThrowsEmailUnchanged(string newEmail)
    {
        var c = Create();
        var user = AddUser(c.Db, "a@example.com");

        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            c.Service.ChangeEmailAsync(user.Id, new ChangeEmailRequest { NewEmail = newEmail, CurrentPassword = Password }));

        Assert.Equal("EmailUnchanged", ex.Error);
    }

    [Fact]
    public async Task EmailTakenByAnotherUser_ThrowsConflict()
    {
        var c = Create();
        var user = AddUser(c.Db, "a@example.com");
        AddUser(c.Db, "taken@example.com");

        await Assert.ThrowsAsync<ConflictException>(() =>
            c.Service.ChangeEmailAsync(user.Id, new ChangeEmailRequest { NewEmail = "taken@example.com", CurrentPassword = Password }));
    }

    [Fact]
    public async Task EmailHeldBySoftDeletedUser_ThrowsConflict()
    {
        var c = Create();
        var user = AddUser(c.Db, "a@example.com");
        var deleted = AddUser(c.Db, "gone@example.com");
        deleted.DeletedAt = DateTime.UtcNow;
        c.Db.SaveChanges();

        await Assert.ThrowsAsync<ConflictException>(() =>
            c.Service.ChangeEmailAsync(user.Id, new ChangeEmailRequest { NewEmail = "gone@example.com", CurrentPassword = Password }));
    }

    [Fact]
    public async Task Success_SetsEmailUnverified_RevokesRefreshTokens_ClearsCache_AndSendsVerification()
    {
        var c = Create();
        var user = AddUser(c.Db, "a@example.com", verified: true);
        c.Db.RefreshTokens.AddRange(
            new RefreshToken { Id = Guid.NewGuid(), UserId = user.Id, FamilyId = Guid.NewGuid(), TokenHash = "t1", CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(7) },
            new RefreshToken { Id = Guid.NewGuid(), UserId = user.Id, FamilyId = Guid.NewGuid(), TokenHash = "t2", CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(7) });
        c.Db.SaveChanges();

        var result = await c.Service.ChangeEmailAsync(user.Id, new ChangeEmailRequest { NewEmail = "  New@Example.com ", CurrentPassword = Password });

        Assert.Equal("New@Example.com", result.Email);
        Assert.False(result.IsEmailVerified);
        Assert.True(result.HasPassword);

        var stored = await c.Db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.Equal("New@Example.com", stored.Email);
        Assert.False(stored.IsEmailVerified);
        Assert.Null(stored.EmailVerifiedAt);

        var tokens = await c.Db.RefreshTokens.AsNoTracking().Where(t => t.UserId == user.Id).ToListAsync();
        Assert.Equal(2, tokens.Count);
        Assert.All(tokens, t =>
        {
            Assert.NotNull(t.RevokedAt);
            Assert.Equal("email_changed", t.RevokedReason);
        });

        c.Status.Verify(s => s.Invalidate(user.Id), Times.Once);
        c.Sender.Verify(s => s.InvalidateOutstandingTokensAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        c.Sender.Verify(s => s.SendVerificationAsync(It.Is<User>(u => u.Id == user.Id && u.Email == "New@Example.com"), It.IsAny<CancellationToken>()), Times.Once);
    }
}
