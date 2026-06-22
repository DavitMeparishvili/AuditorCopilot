using Anthropic;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Backend.Middleware;
using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Core.Matching;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Core.Reconciliation;
using AuditorCopilot.Core.Tools;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Letters;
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

// Phase 2 configuration (§4.11). Validation-on-start: a bad value is fatal with a named key.
builder.Services.AddOptions<ReconciliationOptions>()
    .Bind(builder.Configuration.GetSection("Reconciliation"))
    .Validate(o => o.RoundingTolerance > 0, "Reconciliation:RoundingTolerance must be > 0")
    .Validate(o => !o.MaterialityThreshold.HasValue || o.MaterialityThreshold.Value > 0,
        "Reconciliation:MaterialityThreshold, if present, must be > 0")
    .Validate(o => o.CurrencyScale is >= 0 and <= 10, "Reconciliation:CurrencyScale must be 0–10")
    .ValidateOnStart();
builder.Services.AddOptions<MatchingOptions>()
    .Bind(builder.Configuration.GetSection("Matching"))
    .Validate(o => o.FuzzyThreshold is >= 0.0 and <= 1.0, "Matching:FuzzyThreshold must be 0.0–1.0")
    .ValidateOnStart();
builder.Services.AddOptions<FilesOptions>()
    .Bind(builder.Configuration.GetSection("Files"))
    .Validate(o => o.MaxRegisteredFiles > 0, "Files:MaxRegisteredFiles must be > 0")
    .ValidateOnStart();

// Phase 3 configuration (§4.9).
builder.Services.AddOptions<LettersOptions>()
    .Bind(builder.Configuration.GetSection("Letters"))
    .Validate(o => o.MaxAccountsPerRun is >= 1 and <= 1000,
        "Letters:MaxAccountsPerRun must be 1–1000")
    .ValidateOnStart();

// Core services
builder.Services.AddSingleton<SessionTokenService>();
builder.Services.AddSingleton<RunLockService>();
builder.Services.AddSingleton<AuditStore>();
builder.Services.AddSingleton<MigrationRunner>();
builder.Services.AddSingleton<AccountingFormatNormalizer>();
builder.Services.AddSingleton<DuckDbConnectionFactory>();
builder.Services.AddSingleton<SelectionLoader>();

// Phase 2: matching, schema inspection, source-file registry, tie-out.
builder.Services.AddSingleton<FuzzyMatcher>();
builder.Services.AddSingleton<FindFuzzyMatchesTool>();
builder.Services.AddSingleton<SchemaInspector>();
builder.Services.AddSingleton<SourceFileRegistry>();
builder.Services.AddSingleton<ILedgerDecimalQuery, DuckLedgerDecimalQuery>();
builder.Services.AddSingleton<TieOutEngine>();

// Phase 3: letter generation engine, store, and terminal tool.
builder.Services.AddSingleton<TemplateEngine>();
builder.Services.AddSingleton<GeneratedDocumentStore>();
builder.Services.AddSingleton<DocumentGenerator>();
// Phase 3.5: wire ReconciliationOptions and DuckDbConnectionFactory for binding-path row queries.
builder.Services.AddSingleton<GenerateConfirmationLettersTool>(sp =>
    new AuditorCopilot.Infrastructure.Letters.GenerateConfirmationLettersTool(
        sp.GetRequiredService<AuditorCopilot.Infrastructure.Letters.DocumentGenerator>(),
        sp.GetRequiredService<AuditorCopilot.Infrastructure.Files.SourceFileRegistry>(),
        sp.GetRequiredService<AuditorCopilot.Infrastructure.DuckDb.SqlGuard>(),
        sp.GetRequiredService<IOptions<AuditorCopilot.Core.LetterGeneration.LettersOptions>>(),
        sp.GetRequiredService<ILogger<AuditorCopilot.Infrastructure.Letters.GenerateConfirmationLettersTool>>(),
        sp.GetService<IOptions<AuditorCopilot.Core.Reconciliation.ReconciliationOptions>>(),
        sp.GetRequiredService<AuditorCopilot.Infrastructure.DuckDb.DuckDbConnectionFactory>()));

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

// Phase 2: apply versioned schema migrations (source_files, …) after chain verification (T-202).
app.Services.GetRequiredService<MigrationRunner>().Apply();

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
