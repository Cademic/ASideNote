using ASideNote.API.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ASideNote.Tests;

public sealed class OriginAuthMiddlewareTests
{
    private const string Secret = "test-origin-secret-value";

    private static OriginAuthMiddleware Create(string? secret, RequestDelegate next)
    {
        var settings = new Dictionary<string, string?>();
        if (secret is not null) settings[OriginAuthMiddleware.ConfigKey] = secret;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new OriginAuthMiddleware(next, config);
    }

    private static async Task<(int Status, bool ReachedNext, long BodyLength)> InvokeAsync(
        string? secret, string method, string path, string? header)
    {
        var reached = false;
        var mw = Create(secret, _ => { reached = true; return Task.CompletedTask; });
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        if (header is not null) ctx.Request.Headers[OriginAuthMiddleware.HeaderName] = header;
        using var body = new MemoryStream();
        ctx.Response.Body = body;

        await mw.InvokeAsync(ctx);
        return (ctx.Response.StatusCode, reached, body.Length);
    }

    private static void AssertBare403((int Status, bool ReachedNext, long BodyLength) r)
    {
        Assert.Equal(StatusCodes.Status403Forbidden, r.Status);
        Assert.False(r.ReachedNext);
        Assert.Equal(0, r.BodyLength);
    }

    private static void AssertPassed((int Status, bool ReachedNext, long BodyLength) r)
    {
        Assert.True(r.ReachedNext);
        Assert.Equal(StatusCodes.Status200OK, r.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Unset_Or_Empty_Secret_Lets_Requests_Pass(string? secret)
    {
        AssertPassed(await InvokeAsync(secret, "GET", "/api/v1/notes", null));
        AssertPassed(await InvokeAsync(secret, "POST", "/hubs/board/negotiate", null));
        AssertPassed(await InvokeAsync(secret, "GET", "/api/v1/notes", "anything"));
    }

    [Fact]
    public async Task Secret_Set_Missing_Or_Wrong_Header_Is_Bare_403_And_Correct_Header_Passes()
    {
        AssertBare403(await InvokeAsync(Secret, "GET", "/api/v1/notes", null));
        foreach (var wrong in new[] { "wrong", "", Secret + "x", Secret.Substring(1), Secret.ToUpperInvariant() })
            AssertBare403(await InvokeAsync(Secret, "GET", "/api/v1/notes", wrong));

        AssertPassed(await InvokeAsync(Secret, "GET", "/api/v1/notes", Secret));
    }

    [Fact]
    public async Task Health_Passes_Without_Header_When_Secret_Set()
    {
        AssertPassed(await InvokeAsync(Secret, "GET", "/health", null));
        AssertPassed(await InvokeAsync(Secret, "GET", "/health/", null));
        AssertPassed(await InvokeAsync(Secret, "GET", "/health/ready", null));
        AssertPassed(await InvokeAsync(Secret, "GET", "/health/live", null));
        AssertPassed(await InvokeAsync(Secret, "GET", "/health/db", null));
        // A path that merely starts with the same letters is not exempt.
        AssertBare403(await InvokeAsync(Secret, "GET", "/healthz", null));
    }

    [Fact]
    public async Task Hub_Negotiate_And_Websocket_Without_Header_Are_403_When_Secret_Set()
    {
        AssertBare403(await InvokeAsync(Secret, "POST", "/hubs/board/negotiate", null));
        AssertBare403(await InvokeAsync(Secret, "POST", "/hubs/notebook/negotiate", "wrong"));
        AssertBare403(await InvokeAsync(Secret, "GET", "/hubs/board", null));
        AssertPassed(await InvokeAsync(Secret, "POST", "/hubs/board/negotiate", Secret));
    }
}
