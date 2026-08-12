using AuditorCopilot.Backend.Services;

namespace AuditorCopilot.Backend.Middleware;

public sealed class SecurityMiddleware(RequestDelegate next, SessionTokenService tokenService)
{
    static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "127.0.0.1:47810", "localhost:47810"
    };

    static readonly HashSet<string> AllowedOrigins = new(StringComparer.OrdinalIgnoreCase)
    {
        "https://localhost:47810", "https://127.0.0.1:47810"
    };

    public async Task InvokeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value ?? "";

        // Exempt: health and static assets
        bool isExempt = path == "/healthz" || !path.StartsWith("/api/") && !path.StartsWith("/hubs/");

        // Rule 1: Host validation (DNS-rebinding defense)
        var host = ctx.Request.Headers.Host.ToString();
        if (!AllowedHosts.Contains(host))
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsJsonAsync(new { error = new { code = "INVALID_HOST", message = "Invalid Host header" } });
            return;
        }

        // Rule 2: Origin check
        var origin = ctx.Request.Headers.Origin.ToString();
        // A sandboxed Electron renderer loaded from disk has an opaque origin, serialized by Chromium
        // as "null". It still needs CORS response headers, but every protected route continues to
        // require the unguessable per-process bearer token supplied through the isolated preload bridge.
        var isOpaqueHubOrigin = string.Equals(origin, "null", StringComparison.Ordinal)
            || string.Equals(origin, "file://", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(origin) && !AllowedOrigins.Contains(origin) && !isOpaqueHubOrigin)
        {
            ctx.Response.StatusCode = 403;
            await ctx.Response.WriteAsJsonAsync(new { error = new { code = "INVALID_ORIGIN", message = "Origin not allowed" } });
            return;
        }

        // Do not emit general CORS headers. The sole exception is Electron's opaque file origin.
        if (isOpaqueHubOrigin)
        {
            // Fetch serializes the opaque origin as "null"; Chromium's WebSocket handshake may use
            // "file://" instead. ACAO is needed only for Fetch and therefore remains "null".
            ctx.Response.Headers.AccessControlAllowOrigin = "null";
            ctx.Response.Headers.Vary = "Origin";

            if (HttpMethods.IsOptions(ctx.Request.Method))
            {
                ctx.Response.Headers.AccessControlAllowMethods = "GET, POST, PUT, PATCH, DELETE, OPTIONS";
                ctx.Response.Headers.AccessControlAllowHeaders = "Authorization, Content-Type";
                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
        }

        ctx.Response.OnStarting(() =>
        {
            if (!isOpaqueHubOrigin)
            {
                ctx.Response.Headers.Remove("Access-Control-Allow-Origin");
                ctx.Response.Headers.Remove("Access-Control-Allow-Credentials");
            }
            return Task.CompletedTask;
        });

        // Rule 3: Token auth for /api/* and /hubs/*
        if (!isExempt)
        {
            // SignalR uses ?access_token= query param
            var token = ctx.Request.Headers.Authorization.ToString() is { Length: > 7 } auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? auth["Bearer ".Length..].Trim()
                : ctx.Request.Query["access_token"].ToString();

            if (string.IsNullOrEmpty(token) || token != tokenService.Token)
            {
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error = new { code = "INVALID_TOKEN", message = "Missing or invalid bearer token" } });
                return;
            }
        }

        await next(ctx);
    }
}
