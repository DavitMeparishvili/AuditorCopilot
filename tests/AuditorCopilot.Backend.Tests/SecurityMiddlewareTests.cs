using AuditorCopilot.Backend.Middleware;
using AuditorCopilot.Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AuditorCopilot.Backend.Tests;

/// <summary>
/// Unit tests for SecurityMiddleware without spinning up the full WebApplication.
/// </summary>
public sealed class SecurityMiddlewareTests
{
    readonly SessionTokenService _tokenService = new();

    HttpContext BuildContext(
        string path = "/api/audit/chat",
        string? host = "127.0.0.1:47810",
        string? origin = null,
        string? authHeader = null,
        string? queryToken = null)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = path;
        if (host != null) ctx.Request.Headers.Host = host;
        if (origin != null) ctx.Request.Headers.Origin = origin;
        if (authHeader != null) ctx.Request.Headers.Authorization = authHeader;
        if (queryToken != null) ctx.Request.QueryString = new QueryString($"?access_token={queryToken}");
        ctx.Response.Body = new System.IO.MemoryStream();
        return ctx;
    }

    async Task<int> InvokeAsync(HttpContext ctx)
    {
        var middleware = new SecurityMiddleware(_ => Task.CompletedTask, _tokenService);
        await middleware.InvokeAsync(ctx);
        return ctx.Response.StatusCode;
    }

    [Theory]
    [InlineData("evil.com:80")]
    [InlineData("attacker.local")]
    public async Task InvalidHost_Returns400(string host)
    {
        var ctx = BuildContext(host: host, authHeader: $"Bearer {_tokenService.Token}");
        Assert.Equal(400, await InvokeAsync(ctx));
    }

    [Theory]
    [InlineData("https://evil.com")]
    [InlineData("http://localhost:47810")]
    public async Task InvalidOrigin_Returns403(string origin)
    {
        var ctx = BuildContext(origin: origin, authHeader: $"Bearer {_tokenService.Token}");
        Assert.Equal(403, await InvokeAsync(ctx));
    }

    [Fact]
    public async Task MissingToken_Returns401()
    {
        var ctx = BuildContext();
        Assert.Equal(401, await InvokeAsync(ctx));
    }

    [Fact]
    public async Task WrongToken_Returns401()
    {
        var ctx = BuildContext(authHeader: "Bearer wrong-token");
        Assert.Equal(401, await InvokeAsync(ctx));
    }

    [Fact]
    public async Task ValidTokenHeader_Passes()
    {
        int nextCalled = 0;
        var middleware = new SecurityMiddleware(_ => { nextCalled++; return Task.CompletedTask; }, _tokenService);
        var ctx = BuildContext(authHeader: $"Bearer {_tokenService.Token}");
        await middleware.InvokeAsync(ctx);
        Assert.Equal(1, nextCalled);
    }

    [Fact]
    public async Task ValidQueryToken_Passes()
    {
        int nextCalled = 0;
        var middleware = new SecurityMiddleware(_ => { nextCalled++; return Task.CompletedTask; }, _tokenService);
        var ctx = BuildContext(queryToken: _tokenService.Token);
        await middleware.InvokeAsync(ctx);
        Assert.Equal(1, nextCalled);
    }

    // ── Phase 5 (§6, T-544): token-auth across ALL routes incl. the new ones ──

    [Theory]
    [InlineData("/api/models")]
    [InlineData("/api/skills")]
    [InlineData("/api/settings/llm-key")]
    [InlineData("/api/settings/llm-key-status")]
    [InlineData("/api/health/llm")]
    [InlineData("/api/audit/chat")]
    [InlineData("/hubs/session")]
    public async Task EveryProtectedRoute_MissingToken_Returns401(string path)
    {
        var ctx = BuildContext(path: path); // no token
        Assert.Equal(401, await InvokeAsync(ctx));
    }

    [Theory]
    [InlineData("/api/models")]
    [InlineData("/api/skills")]
    [InlineData("/api/settings/llm-key-status")]
    [InlineData("/api/health/llm")]
    public async Task NewRoutes_WithValidToken_PassThrough(string path)
    {
        int nextCalled = 0;
        var middleware = new SecurityMiddleware(_ => { nextCalled++; return Task.CompletedTask; }, _tokenService);
        var ctx = BuildContext(path: path, authHeader: $"Bearer {_tokenService.Token}");
        await middleware.InvokeAsync(ctx);
        Assert.Equal(1, nextCalled);
    }

    [Fact]
    public async Task HealthLlmRoute_BadHost_Rejected()
    {
        var ctx = BuildContext(path: "/api/health/llm", host: "evil.com", authHeader: $"Bearer {_tokenService.Token}");
        Assert.Equal(400, await InvokeAsync(ctx));
    }

    [Fact]
    public async Task HealthzExemptFromToken()
    {
        int nextCalled = 0;
        var middleware = new SecurityMiddleware(_ => { nextCalled++; return Task.CompletedTask; }, _tokenService);
        var ctx = BuildContext(path: "/healthz"); // no token
        await middleware.InvokeAsync(ctx);
        Assert.Equal(1, nextCalled);
    }

    [Fact]
    public async Task NoCorsHeadersEmitted()
    {
        var ctx = BuildContext(
            origin: "https://127.0.0.1:47810",
            authHeader: $"Bearer {_tokenService.Token}");
        await InvokeAsync(ctx);
        Assert.False(ctx.Response.Headers.ContainsKey("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task OpaqueElectronOrigin_WithValidToken_PassesWithNarrowCorsHeader()
    {
        int nextCalled = 0;
        var middleware = new SecurityMiddleware(_ => { nextCalled++; return Task.CompletedTask; }, _tokenService);
        var ctx = BuildContext(origin: "null", authHeader: $"Bearer {_tokenService.Token}");

        await middleware.InvokeAsync(ctx);

        Assert.Equal(1, nextCalled);
        Assert.Equal("null", ctx.Response.Headers.AccessControlAllowOrigin);
        Assert.False(ctx.Response.Headers.ContainsKey("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task OpaqueElectronOrigin_Preflight_IsNarrowlyAllowedWithoutToken()
    {
        var ctx = BuildContext(origin: "null");
        ctx.Request.Method = HttpMethods.Options;

        Assert.Equal(204, await InvokeAsync(ctx));
        Assert.Equal("null", ctx.Response.Headers.AccessControlAllowOrigin);
        Assert.Contains("Authorization", ctx.Response.Headers.AccessControlAllowHeaders.ToString());
    }

    [Fact]
    public async Task ElectronFileOrigin_WithSignalRToken_Passes()
    {
        int nextCalled = 0;
        var middleware = new SecurityMiddleware(_ => { nextCalled++; return Task.CompletedTask; }, _tokenService);
        var ctx = BuildContext(path: "/hubs/session", origin: "file://", queryToken: _tokenService.Token);

        await middleware.InvokeAsync(ctx);

        Assert.Equal(1, nextCalled);
    }
}
