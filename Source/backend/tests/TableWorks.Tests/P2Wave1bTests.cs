using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ASideNote.API.Middleware;
using ASideNote.API.Services;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.DTOs.Auth;
using ASideNote.Application.DTOs.Notes;
using ASideNote.Application.Interfaces;
using ASideNote.Application.Services;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Data;
using ASideNote.Infrastructure.Repositories;
using ASideNote.Infrastructure.Services;
using Xunit;

namespace ASideNote.Tests;

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
        if (state is IEnumerable<KeyValuePair<string, object?>> kvs)
            foreach (var kv in kvs) Messages.Add($"{kv.Key}={kv.Value}");
    }
}

public sealed class P2Wave1bTests
{
    // ---------------- #11 error contract ----------------
    private static async Task<(int Status, string Body)> RunMiddleware(Exception ex)
    {
        var mw = new ExceptionHandlingMiddleware(_ => throw ex, NullLogger<ExceptionHandlingMiddleware>.Instance, Mock.Of<IWebHostEnvironment>());
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();
        await mw.InvokeAsync(ctx);
        ctx.Response.Body.Position = 0;
        return (ctx.Response.StatusCode, await new StreamReader(ctx.Response.Body).ReadToEndAsync());
    }

    [Fact]
    public async Task Middleware_Forbidden_Is403WithCode()
    {
        var (status, body) = await RunMiddleware(new ForbiddenException("No."));
        Assert.Equal(403, status);
        Assert.Equal("forbidden", JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Middleware_InvalidOperation_Is500Generic_NoInternalMessage()
    {
        var (status, body) = await RunMiddleware(new InvalidOperationException("The instance of entity type 'User' cannot be tracked SECRET-INTERNAL"));
        Assert.Equal(500, status);
        Assert.DoesNotContain("SECRET-INTERNAL", body);
        Assert.Equal("An unexpected error occurred.", JsonDocument.Parse(body).RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Middleware_UnhandledException_Is500Generic()
    {
        var (status, body) = await RunMiddleware(new Exception("connection string Host=db;Password=SECRET-INTERNAL"));
        Assert.Equal(500, status);
        Assert.DoesNotContain("SECRET-INTERNAL", body);
        Assert.Equal("InternalServerError", JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Middleware_FrameworkKeyNotFound_DoesNotLeakKey()
    {
        Exception thrown;
        try { _ = new Dictionary<string, int>()["SECRET-INTERNAL"]; throw new Exception(); }
        catch (KeyNotFoundException e) { thrown = e; }
        var (status, body) = await RunMiddleware(thrown);
        Assert.Equal(404, status);
        Assert.DoesNotContain("SECRET-INTERNAL", body);
    }

    // ---------------- Notes: viewer 403 ----------------
    private static (NoteService Svc, AppDbContext Db, Mock<IBoardAccessService> Access, Mock<IBoardHubBroadcaster> Hub) NewNoteService()
    {
        var db = TestSupport.NewDb();
        var access = new Mock<IBoardAccessService>();
        var hub = new Mock<IBoardHubBroadcaster>();
        var uow = new UnitOfWork(db);
        var svc = new NoteService(
            new Repository<Note>(db), uow,
            Mock.Of<IImageStorageService>(), Mock.Of<IUserStorageService>(),
            access.Object, hub.Object,
            new OwnershipService(new Repository<Folder>(db), new Repository<Project>(db), new Repository<ProjectMember>(db)),
            new RichTextSanitizer());
        return (svc, db, access, hub);
    }

    private static (User Owner, Board Board, Note Note) SeedBoardNote(AppDbContext db)
    {
        var owner = TestSupport.NewUser("owner@example.com");
        var board = new Board { Id = Guid.NewGuid(), UserId = owner.Id, Name = "b" };
        var note = new Note { Id = Guid.NewGuid(), UserId = owner.Id, BoardId = board.Id, Content = "<p>x</p>" };
        db.AddRange(owner, board, note);
        db.SaveChanges();
        return (owner, board, note);
    }

    [Fact]
    public async Task Viewer_PatchNote_Is403_Stranger_Is404()
    {
        var (svc, db, access, _) = NewNoteService();
        var (_, board, note) = SeedBoardNote(db);
        var viewer = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        access.Setup(a => a.HasWriteAccessAsync(It.IsAny<Guid>(), board.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        access.Setup(a => a.HasReadAccessAsync(viewer, board.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        access.Setup(a => a.HasReadAccessAsync(stranger, board.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        await Assert.ThrowsAsync<ForbiddenException>(() => svc.PatchNoteContentAsync(viewer, note.Id, new PatchNoteRequest { Content = "<p>y</p>" }));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => svc.PatchNoteContentAsync(stranger, note.Id, new PatchNoteRequest { Content = "<p>y</p>" }));
    }

    [Fact]
    public async Task PatchNote_SanitizesContent()
    {
        var (svc, db, access, _) = NewNoteService();
        var (owner, board, note) = SeedBoardNote(db);
        access.Setup(a => a.HasWriteAccessAsync(owner.Id, board.Id, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await svc.PatchNoteContentAsync(owner.Id, note.Id, new PatchNoteRequest { Content = "<p onclick=\"alert(1)\">hi<script>alert(2)</script></p>" });
        var saved = db.Set<Note>().Single(n => n.Id == note.Id).Content;
        Assert.Equal("<p>hi</p>", saved);
    }

    // ---------------- #13 no tokens in logs ----------------
    [Fact]
    public async Task ConsoleEmailService_NeverLogsTokenOrUrl()
    {
        var logger = new ListLogger<ConsoleEmailService>();
        var svc = new ConsoleEmailService(logger);
        const string token = "RAWTOKEN-abc123";
        await svc.SendVerificationEmailAsync("u@example.com", "user1", $"http://localhost:5173/verify-email?token={token}");
        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, m => m.Contains(token) || m.Contains("verify-email") || m.Contains("u@example.com"));
    }

    // ---------------- #14 enumeration / B token binding ----------------
    private static (AuthService Svc, AppDbContext Db, Mock<IPasswordHasher> Hasher, Mock<IEmailVerificationSender> Sender) NewAuth()
    {
        var db = TestSupport.NewDb();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("dummy-hash");
        var sender = new Mock<IEmailVerificationSender>();
        var svc = new AuthService(
            new Repository<User>(db), new Repository<RefreshToken>(db), new Repository<EmailVerificationToken>(db),
            new Repository<ExternalLogin>(db), new UnitOfWork(db), hasher.Object, Mock.Of<ITokenService>(),
            sender.Object, Mock.Of<IDbExceptionClassifier>(), new RefreshTokenStore(db),
            NullLogger<AuthService>.Instance, Mock.Of<IUserService>(), Mock.Of<IEmailVerificationStatusService>(),
            new EmailVerificationTokenStore(db));
        return (svc, db, hasher, sender);
    }

    [Fact]
    public async Task Register_NewAndExistingEmail_ReturnSameResponse_AndExistingSendsNothing()
    {
        var (svc, db, _, sender) = NewAuth();
        var existing = TestSupport.NewUser("taken@example.com");
        db.Users.Add(existing);
        db.SaveChanges();

        var a = await svc.RegisterAsync(new RegisterRequest { Email = "fresh@example.com", Username = "fresh1", Password = "Passw0rd!x" });
        var b = await svc.RegisterAsync(new RegisterRequest { Email = "taken@example.com", Username = "fresh2", Password = "Passw0rd!x" });

        Assert.Equal(JsonSerializer.Serialize(a), JsonSerializer.Serialize(b));
        Assert.Equal(1, db.Users.Count(u => u.Email == "taken@example.com"));
        Assert.False(db.Users.Any(u => u.Username == "fresh2"));
        sender.Verify(s => s.SendVerificationAsync(It.Is<User>(u => u.Email == "fresh@example.com"), It.IsAny<CancellationToken>()), Times.Once);
        sender.Verify(s => s.SendVerificationAsync(It.Is<User>(u => u.Email == "taken@example.com"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Register_TakenUsername_Is409()
    {
        var (svc, db, _, _) = NewAuth();
        var existing = TestSupport.NewUser("x@example.com");
        db.Users.Add(existing);
        db.SaveChanges();
        await Assert.ThrowsAsync<ConflictException>(() => svc.RegisterAsync(new RegisterRequest { Email = "y@example.com", Username = existing.Username, Password = "Passw0rd!x" }));
    }

    [Fact]
    public async Task Login_UnknownEmail_StillVerifiesAgainstDummyHash()
    {
        var (svc, _, hasher, _) = NewAuth();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.LoginAsync(new LoginRequest { Email = "nobody@example.com", Password = "whatever1" }));
        hasher.Verify(h => h.VerifyPassword("whatever1", "dummy-hash"), Times.Once);
    }

    [Fact]
    public async Task Resend_UnknownVerifiedAndThrottled_AllReturnSilently()
    {
        var (svc, db, _, sender) = NewAuth();
        var verified = TestSupport.NewUser("v@example.com", verified: true);
        var pending = TestSupport.NewUser("p@example.com", verified: false);
        db.Users.AddRange(verified, pending);
        db.Add(new EmailVerificationToken { Id = Guid.NewGuid(), UserId = pending.Id, TokenHash = "h", Email = pending.Email, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddHours(1) });
        db.SaveChanges();

        await svc.ResendVerificationAsync("nobody@example.com");
        await svc.ResendVerificationAsync("v@example.com");
        await svc.ResendVerificationAsync("p@example.com"); // throttled: no 409
        sender.Verify(s => s.SendVerificationAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static EmailVerificationToken SeedToken(AppDbContext db, User user, string raw, string email)
    {
        var t = new EmailVerificationToken
        {
            Id = Guid.NewGuid(), UserId = user.Id, TokenHash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw))), Email = email,
            CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddHours(1)
        };
        db.Add(t);
        db.SaveChanges();
        return t;
    }

    [Fact]
    public async Task VerifyEmail_MatchingEmail_Verifies_AndSecondUseIsRejected()
    {
        var (svc, db, _, _) = NewAuth();
        var user = TestSupport.NewUser("me@example.com", verified: false);
        db.Users.Add(user);
        db.SaveChanges();
        var t = SeedToken(db, user, "raw-ok", "ME@example.com");

        await svc.VerifyEmailAsync("raw-ok");
        Assert.True(db.Users.Single(u => u.Id == user.Id).IsEmailVerified);
        Assert.NotNull(db.EmailVerificationTokens.Single(x => x.Id == t.Id).ConsumedAt);

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => svc.VerifyEmailAsync("raw-ok"));
        Assert.Equal("VerificationTokenUsed", ex.Error);
    }

    [Fact]
    public async Task VerifyEmail_EmailChangedSinceIssue_ConsumesToken_ReturnsGenericInvalid()
    {
        var (svc, db, _, _) = NewAuth();
        var user = TestSupport.NewUser("new@example.com", verified: false);
        db.Users.Add(user);
        db.SaveChanges();
        var t = SeedToken(db, user, "raw-old", "old@example.com");

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => svc.VerifyEmailAsync("raw-old"));
        Assert.Equal("InvalidVerificationToken", ex.Error);
        Assert.Equal("Invalid verification token.", ex.Message);
        Assert.False(db.Users.Single(u => u.Id == user.Id).IsEmailVerified);
        Assert.NotNull(db.EmailVerificationTokens.Single(x => x.Id == t.Id).ConsumedAt);
    }

    [Fact]
    public async Task EmailVerificationTokenStore_SecondConsumeFails()
    {
        var db = TestSupport.NewDb();
        var user = TestSupport.NewUser();
        db.Users.Add(user);
        db.SaveChanges();
        var t = SeedToken(db, user, "r", user.Email);
        var store = new EmailVerificationTokenStore(db);
        Assert.True(await store.TryConsumeAsync(t.Id, DateTime.UtcNow));
        Assert.False(await store.TryConsumeAsync(t.Id, DateTime.UtcNow));
    }

    // ---------------- #15 search never matches email ----------------
    [Fact]
    public async Task SearchUsers_DoesNotMatchEmail_MatchesUsername()
    {
        var db = TestSupport.NewDb();
        var me = TestSupport.NewUser("me@example.com");
        var target = TestSupport.NewUser("zebra.secret@example.com");
        target.Username = "plainname";
        db.Users.AddRange(me, target);
        db.SaveChanges();
        var svc = new UserService(
            new Repository<User>(db), new Repository<UserPreferences>(db), new Repository<RefreshToken>(db),
            new Repository<FriendRequest>(db), new UnitOfWork(db), Mock.Of<IPasswordHasher>(), Mock.Of<IConfiguration>(),
            Mock.Of<IEmailVerificationSender>(), Mock.Of<IEmailVerificationStatusService>(), Mock.Of<IDbExceptionClassifier>(), Mock.Of<IUserSessionRevoker>());

        Assert.Empty(await svc.SearchUsersAsync(me.Id, "zebra", 20));
        Assert.Empty(await svc.SearchUsersAsync(me.Id, "zebra.secret@example.com", 20));
        Assert.Single(await svc.SearchUsersAsync(me.Id, "plain", 20));
    }

    // ---------------- #12 client IP resolver ----------------
    [Theory]
    [InlineData("203.0.113.9", "1.1.1.1, 2.2.2.2", "10.0.0.1", "203.0.113.9")]
    [InlineData(null, "6.6.6.6, 198.51.100.7, 172.70.1.1", "10.0.0.1", "198.51.100.7")]
    [InlineData(null, "198.51.100.7, 172.70.1.1", "10.0.0.1", "198.51.100.7")]
    [InlineData(null, "172.70.1.1", "10.0.0.1", "10.0.0.1")]
    [InlineData("not-an-ip", "spoof, 198.51.100.7, 172.70.1.1", "10.0.0.1", "198.51.100.7")]
    [InlineData(null, "1.2.3.4, garbage, 172.70.1.1", "10.0.0.1", "10.0.0.1")]
    [InlineData("2001:db8::1", null, "10.0.0.1", "2001:db8::1")]
    [InlineData(null, null, null, "unknown")]
    [InlineData("1", null, "10.0.0.1", "10.0.0.1")]
    public void ClientIpResolver_Order(string? cf, string? xff, string? remote, string expected)
    {
        Assert.Equal(expected, ClientIpResolver.Resolve(cf, xff, remote is null ? null : IPAddress.Parse(remote)));
    }

    [Fact]
    public void ClientIpResolver_FromHttpContext_NeverUsesLeftmostXff()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers["X-Forwarded-For"] = "9.9.9.9, 198.51.100.7, 172.70.1.1";
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        Assert.Equal("198.51.100.7", ClientIpResolver.Resolve(ctx));
    }

    [Fact]
    public async Task ClientIpDiagnostics_LogsOnlyTheThreeValues()
    {
        var logger = new ListLogger<ClientIpDiagnosticsMiddleware>();
        var mw = new ClientIpDiagnosticsMiddleware(_ => Task.CompletedTask, logger);
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers["CF-Connecting-IP"] = "203.0.113.9";
        ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.9, 172.70.1.1";
        ctx.Request.Headers["Authorization"] = "Bearer SECRET-INTERNAL";
        ctx.Request.Headers["Cookie"] = "sid=SECRET-INTERNAL";
        await mw.InvokeAsync(ctx);
        await mw.InvokeAsync(ctx);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("SECRET-INTERNAL"));
        // At most one log line (static flag: another test/process may already have logged it).
        Assert.True(logger.Messages.Count(m => m.StartsWith("Client IP check")) <= 1);
    }

    // ---------------- A sanitizer ----------------
    [Theory]
    [InlineData("<p>hi<script>alert(1)</script></p>", "<p>hi</p>")]
    [InlineData("<p onclick=\"alert(1)\">x</p>", "<p>x</p>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "<a>x</a>")]
    [InlineData("<iframe src=\"https://evil.example\"></iframe><p>x</p>", "<p>x</p>")]
    [InlineData("<img src=\"x\" onerror=\"alert(1)\">", "<img src=\"x\">")]
    // The CSS parser normalizes color values to rgba(); the color itself is preserved.
    [InlineData("<span style=\"background-image:url(https://evil.example/x.png);color:red\">x</span>", "<span style=\"color: rgba(255, 0, 0, 1)\">x</span>")]
    [InlineData("<span style=\"color:red;position:fixed;top:0\">x</span>", "<span style=\"color: rgba(255, 0, 0, 1)\">x</span>")]
    [InlineData("<svg><script>alert(1)</script></svg><p>x</p>", "<p>x</p>")]
    [InlineData("<a href=\"data:text/html,&lt;script&gt;alert(1)&lt;/script&gt;\">x</a>", "<a>x</a>")]
    [InlineData("<p class=\"evil\" id=\"x\">x</p>", "<p>x</p>")]
    public void Sanitizer_StripsXss(string input, string expected)
    {
        Assert.Equal(expected, new RichTextSanitizer().Sanitize(input));
    }

    [Theory]
    [InlineData("<p>Hello <strong>bold</strong> <em>it</em> <u>u</u> <s>s</s> <code>c</code></p>")]
    [InlineData("<ul><li><p>one</p></li></ul><ol><li><p>two</p></li></ol><blockquote><p>q</p></blockquote><hr><pre><code>x</code></pre>")]
    [InlineData("<p><a href=\"https://example.com\">link</a></p>")]
    [InlineData("<p><span style=\"color: rgba(255, 0, 0, 1)\">red</span></p>")]
    [InlineData("<p><mark data-color=\"#fef08a\" style=\"background-color: rgba(254, 240, 138, 1)\">hl</mark></p>")]
    [InlineData("<p><img src=\"https://cdn.example.com/a.png\" alt=\"a\"></p>")]
    [InlineData("<p>x<sub>2</sub>y<sup>3</sup><br>z</p>")]
    public void Sanitizer_KeepsNormalAndColoredEditorHtml(string html)
    {
        Assert.Equal(html, new RichTextSanitizer().Sanitize(html));
    }

    [Theory]
    [InlineData("<p><span style=\"color: #ff0000\">red</span></p>", "<p><span style=\"color: rgba(255, 0, 0, 1)\">red</span></p>")]
    [InlineData("<p><span style=\"color: rgb(37, 99, 235)\">blue</span></p>", "<p><span style=\"color: rgba(37, 99, 235, 1)\">blue</span></p>")]
    public void Sanitizer_KeepsTipTapColors_NormalizedToRgba(string input, string expected)
    {
        Assert.Equal(expected, new RichTextSanitizer().Sanitize(input));
    }
}
