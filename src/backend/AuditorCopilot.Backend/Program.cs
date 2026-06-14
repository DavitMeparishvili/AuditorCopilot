using Anthropic;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Backend.Middleware;
using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Llm;
using Microsoft.Extensions.Options;

const int Port = 47810;

var builder = WebApplication.CreateBuilder(args);

// Bind only to localhost — no public interface.
// In production installs the installer sets AUDITORCOPILOT_CERT_PATH + AUDITORCOPILOT_CERT_PASSWORD
// so Kestrel uses the machine-generated PFX instead of the ASP.NET dev cert.
builder.WebHost.ConfigureKestrel((ctx, k) =>
{
    k.ListenLocalhost(Port, o =>
    {
        var certPath = Environment.GetEnvironmentVariable("AUDITORCOPILOT_CERT_PATH");
        var certPass = Environment.GetEnvironmentVariable("AUDITORCOPILOT_CERT_PASSWORD") ?? "";
        if (!string.IsNullOrEmpty(certPath) && File.Exists(certPath))
            o.UseHttps(certPath, certPass);
        else
            o.UseHttps();
    });
});

// Configuration
builder.Services.AddOptions<LlmOptions>().Bind(builder.Configuration.GetSection("Llm")).ValidateOnStart();
builder.Services.AddOptions<DuckOptions>().Bind(builder.Configuration.GetSection("Duck")).ValidateOnStart();
builder.Services.AddOptions<AuditOptions>().Bind(builder.Configuration.GetSection("Audit")).ValidateOnStart();
builder.Services.AddOptions<AgentOptions>().Bind(builder.Configuration.GetSection("Agent")).ValidateOnStart();
builder.Services.AddOptions<EngagementOptions>()
    .Bind(builder.Configuration.GetSection("Engagement"))
    .Validate(o => !string.IsNullOrWhiteSpace(o.RootPath), "Engagement:RootPath is required")
    .ValidateOnStart();

// Core services
builder.Services.AddSingleton<SessionTokenService>();
builder.Services.AddSingleton<RunLockService>();
builder.Services.AddSingleton<AuditStore>();
builder.Services.AddSingleton<DuckDbConnectionFactory>();
builder.Services.AddSingleton<SelectionLoader>();

// SqlGuard — scoped to engagement root
builder.Services.AddSingleton<SqlGuard>(sp =>
{
    var engOpts = sp.GetRequiredService<IOptions<EngagementOptions>>().Value;
    var duckOpts = sp.GetRequiredService<IOptions<DuckOptions>>().Value;
    return new SqlGuard(engOpts.RootPath, duckOpts.RowCap);
});

// EngagementFileInspector — scoped to engagement root (lists CSV columns for the agent)
builder.Services.AddSingleton<EngagementFileInspector>(sp =>
{
    var engOpts = sp.GetRequiredService<IOptions<EngagementOptions>>().Value;
    return new EngagementFileInspector(engOpts.RootPath,
        sp.GetRequiredService<ILogger<EngagementFileInspector>>());
});

// LLM gateway — provider selected by Llm:Provider (anthropic | gemini)
var llmProvider = (builder.Configuration["Llm:Provider"] ?? "anthropic").Trim().ToLowerInvariant();
if (llmProvider == "gemini")
{
    // Gemini via Google's native generateContent REST API.
    // Key resolution order: AUDITORCOPILOT_GEMINI_APIKEY → AUDITORCOPILOT_LLM_APIKEY.
    builder.Services.AddSingleton<ILlmGateway>(sp =>
    {
        var apiKey = builder.Configuration["AUDITORCOPILOT_GEMINI_APIKEY"]
            ?? Environment.GetEnvironmentVariable("AUDITORCOPILOT_GEMINI_APIKEY")
            ?? builder.Configuration["AUDITORCOPILOT_LLM_APIKEY"]
            ?? Environment.GetEnvironmentVariable("AUDITORCOPILOT_LLM_APIKEY")
            ?? throw new InvalidOperationException("AUDITORCOPILOT_GEMINI_APIKEY is not set. Use user-secrets or env var.");
        return new GeminiLlmGateway(
            apiKey,
            sp.GetRequiredService<IOptions<LlmOptions>>(),
            sp.GetRequiredService<ILogger<GeminiLlmGateway>>());
    });
}
else
{
    builder.Services.AddSingleton<IAnthropicClient>(sp =>
    {
        var apiKey = builder.Configuration["AUDITORCOPILOT_LLM_APIKEY"]
            ?? Environment.GetEnvironmentVariable("AUDITORCOPILOT_LLM_APIKEY")
            ?? throw new InvalidOperationException("AUDITORCOPILOT_LLM_APIKEY is not set. Use user-secrets or env var.");
        return new AnthropicClient(new Anthropic.Core.ClientOptions { ApiKey = apiKey });
    });
    builder.Services.AddSingleton<ILlmGateway, AnthropicLlmGateway>();
}

// Agent
// Note: ExecuteLedgerQueryTool is NOT registered in DI — it is created per-run in
// AuditController with the run's DuckDB connection (which holds the selected_range table).
builder.Services.AddSingleton<IProposalValidator, ProposalValidator>();
builder.Services.AddSingleton<AgentRunner>();

// ASP.NET
builder.Services.AddControllers();
builder.Services.AddSignalR();

var app = builder.Build();

// Startup checks
var tokenService = app.Services.GetRequiredService<SessionTokenService>();
tokenService.WriteSessionFile(Port);

var auditStore = app.Services.GetRequiredService<AuditStore>();
var chainOk = auditStore.VerifyChain();
if (!chainOk)
    app.Logger.LogCritical("AUDIT CHAIN IS BROKEN — review audit.db before continuing");

// Middleware pipeline
app.UseMiddleware<SecurityMiddleware>();
app.UseStaticFiles(); // serves addin build output from wwwroot

// Token injection into taskpane.html
app.MapGet("/taskpane.html", async (HttpContext ctx, SessionTokenService ts) =>
{
    var webRoot = app.Environment.WebRootPath
        ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
    var htmlPath = Path.Combine(webRoot, "taskpane.html");
    if (!File.Exists(htmlPath))
    {
        ctx.Response.StatusCode = 503;
        await ctx.Response.WriteAsync("Add-in not built yet. Run: cd src/addin && npm run build");
        return;
    }
    var html = await File.ReadAllTextAsync(htmlPath);
    var script = $"<script>window.__AC_BOOTSTRAP__={{token:\"{ts.Token}\",apiBase:\"https://localhost:{Port}\"}};</script>";
    html = html.Replace("</head>", script + "</head>", StringComparison.OrdinalIgnoreCase);
    ctx.Response.ContentType = "text/html";
    await ctx.Response.WriteAsync(html);
});

app.MapControllers();
app.MapHub<SessionHub>("/hubs/session");

// Probe if port is taken — Kestrel will throw on bind, so we just run
try
{
    app.Run();
}
catch (Exception ex) when (ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
    || ex.Message.Contains("Only one usage", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine($"[FATAL] Port {Port} is already in use. AuditorCopilot backend cannot start.");
    Environment.Exit(1);
}
