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

// Bind only to localhost — no public interface
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenLocalhost(Port, o => o.UseHttps());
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

// LLM gateway — Anthropic
builder.Services.AddSingleton<IAnthropicClient>(sp =>
{
    var apiKey = builder.Configuration["AUDITORCOPILOT_LLM_APIKEY"]
        ?? Environment.GetEnvironmentVariable("AUDITORCOPILOT_LLM_APIKEY")
        ?? throw new InvalidOperationException("AUDITORCOPILOT_LLM_APIKEY is not set. Use user-secrets or env var.");
    return new AnthropicClient(new Anthropic.Core.ClientOptions { ApiKey = apiKey });
});
builder.Services.AddSingleton<ILlmGateway, AnthropicLlmGateway>();

// Tools
builder.Services.AddSingleton<IToolHandler, ExecuteLedgerQueryTool>(sp =>
{
    var conn = sp.GetRequiredService<DuckDbConnectionFactory>().CreateRunConnection();
    return new ExecuteLedgerQueryTool(
        conn,
        sp.GetRequiredService<SqlGuard>(),
        sp.GetRequiredService<IOptions<DuckOptions>>(),
        sp.GetRequiredService<ILogger<ExecuteLedgerQueryTool>>());
});

// Agent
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
    var html = await File.ReadAllTextAsync(
        Path.Combine(app.Environment.WebRootPath, "taskpane.html"));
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
