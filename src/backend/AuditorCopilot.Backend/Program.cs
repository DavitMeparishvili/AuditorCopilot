using Anthropic;
using AuditorCopilot.Backend.Hubs;
using AuditorCopilot.Backend.Middleware;
using AuditorCopilot.Backend.Services;
using AuditorCopilot.Core.Agent;
using AuditorCopilot.Core.LetterGeneration;
using AuditorCopilot.Core.Matching;
using AuditorCopilot.Core.Embeddings;
using AuditorCopilot.Core.Models;
using AuditorCopilot.Core.Normalization;
using AuditorCopilot.Core.Rag;
using AuditorCopilot.Core.Reconciliation;
using AuditorCopilot.Core.Security;
using AuditorCopilot.Core.Skills;
using AuditorCopilot.Core.Tools;
using AuditorCopilot.Infrastructure.Audit;
using AuditorCopilot.Infrastructure.Files;
using AuditorCopilot.Infrastructure.DuckDb;
using AuditorCopilot.Infrastructure.Letters;
using AuditorCopilot.Infrastructure.Llm;
using AuditorCopilot.Infrastructure.Rag;
using AuditorCopilot.Infrastructure.Security;
using AuditorCopilot.Infrastructure.Skills;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using System.Security.Cryptography.X509Certificates;

const int Port = 47810;
var useInsecureLocalHttp = string.Equals(
    Environment.GetEnvironmentVariable("AUDITORCOPILOT_ALLOW_INSECURE_HTTP"),
    "1", StringComparison.Ordinal);
var backendScheme = useInsecureLocalHttp ? "http" : "https";

var builder = WebApplication.CreateBuilder(args);

// Bind only to localhost — no public interface.
// In production installs the installer sets AUDITORCOPILOT_CERT_PATH + AUDITORCOPILOT_CERT_PASSWORD
// so Kestrel uses the machine-generated PFX instead of the ASP.NET dev cert.
builder.WebHost.ConfigureKestrel((ctx, k) =>
{
    k.ListenLocalhost(Port, o =>
    {
        if (useInsecureLocalHttp)
            return;

        var certPath = Environment.GetEnvironmentVariable("AUDITORCOPILOT_CERT_PATH");
        var certPass = Environment.GetEnvironmentVariable("AUDITORCOPILOT_CERT_PASSWORD") ?? "";
        if (!string.IsNullOrEmpty(certPath) && File.Exists(certPath))
        {
            // Do not persist the imported private key into the user's profile. This supports locked-down
            // desktops and keeps the installer-created key material confined to its PFX file.
            var cert = X509CertificateLoader.LoadPkcs12FromFile(
                certPath, certPass, X509KeyStorageFlags.EphemeralKeySet);
            o.UseHttps(cert);
        }
        else
            o.UseHttps();
    });
});

// Configuration
// Phase 5 (§4.12, D60): presets + validation. Back-compat synthesizes one preset from the legacy
// Llm:Provider/ModelId when none are configured, so existing single-provider deployments work unchanged.
builder.Services.AddOptions<LlmOptions>()
    .Bind(builder.Configuration.GetSection("Llm"))
    .PostConfigure(o => o.EnsureBackCompatPresets())
    .Validate(o => o.Presets.Count > 0, "Llm:Presets must not be empty after back-compat synthesis")
    .Validate(o => o.Presets.All(p =>
            !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Provider) && !string.IsNullOrWhiteSpace(p.ModelId)),
        "every Llm:Preset must have a non-empty id, provider and modelId")
    .Validate(o => o.Presets.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == o.Presets.Count,
        "Llm:Presets contains duplicate preset ids")
    .Validate(o => o.Presets.Any(p => string.Equals(p.Id, o.DefaultPresetId, StringComparison.OrdinalIgnoreCase)),
        "Llm:DefaultPresetId must match a configured preset id")
    .Validate(o => o.HealthProbeSeconds >= 0, "Llm:HealthProbeSeconds must be >= 0")
    .ValidateOnStart();

// Phase 5 (§4.12): skills + PII masking.
builder.Services.AddOptions<SkillsOptions>()
    .Bind(builder.Configuration.GetSection("Skills"))
    .Validate(o => string.IsNullOrWhiteSpace(o.GlobalDir)
            || Directory.Exists(Environment.ExpandEnvironmentVariables(o.GlobalDir)),
        "Skills:GlobalDir is set but the directory does not exist")
    .Validate(o => o.WatchDebounceMs >= 0, "Skills:WatchDebounceMs must be >= 0")
    .ValidateOnStart();
builder.Services.AddOptions<PiiMaskingOptions>()
    .Bind(builder.Configuration.GetSection("Security:PiiMasking"))
    .ValidateOnStart();
builder.Services.AddOptions<DuckOptions>().Bind(builder.Configuration.GetSection("Duck")).ValidateOnStart();
builder.Services.AddOptions<AuditOptions>().Bind(builder.Configuration.GetSection("Audit")).ValidateOnStart();
builder.Services.AddOptions<AgentOptions>().Bind(builder.Configuration.GetSection("Agent")).ValidateOnStart();
builder.Services.AddOptions<EngagementOptions>()
    .Bind(builder.Configuration.GetSection("Engagement"))
    .Validate(o => !string.IsNullOrWhiteSpace(o.RootPath), "Engagement:RootPath is required")
    .ValidateOnStart();
// Phase 6 (§4.11): registered-engagements list location. Empty → %LOCALAPPDATA% default (resolved below).
builder.Services.AddOptions<EngagementsOptions>()
    .Bind(builder.Configuration.GetSection("Engagements"))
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

// Phase 4 configuration (§4.11). RAG tools register only when EmbeddingModelPath is set.
// PostConfigure fills the per-scope index-DB defaults (D54) from the engagement/global roots.
builder.Services.AddOptions<RagOptions>()
    .Bind(builder.Configuration.GetSection("Rag"))
    .PostConfigure(o =>
    {
        var engRoot = builder.Configuration["Engagement:RootPath"];
        if (string.IsNullOrWhiteSpace(o.EngagementIndexPath) && !string.IsNullOrWhiteSpace(engRoot))
            o.EngagementIndexPath = Path.Combine(engRoot, ".audit_index.db");
        if (string.IsNullOrWhiteSpace(o.GlobalIndexPath) && !string.IsNullOrWhiteSpace(o.GlobalLibraryRoot))
            o.GlobalIndexPath = Path.Combine(o.GlobalLibraryRoot, ".global_index.db");
    })
    .Validate(o => !o.Enabled || File.Exists(Environment.ExpandEnvironmentVariables(o.EmbeddingModelPath!)),
        "Rag:EmbeddingModelPath is set but the ONNX model file does not exist")
    .Validate(o => !o.Enabled || File.Exists(Path.Combine(
            Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(o.EmbeddingModelPath!))!, "vocab.txt")),
        "Rag:EmbeddingModelPath requires a sibling vocab.txt that does not exist")
    .Validate(o => o.ChunkSize is >= 16 and <= 512, "Rag:ChunkSize must be 16–512")
    .Validate(o => o.ChunkOverlap >= 0 && o.ChunkOverlap < o.ChunkSize, "Rag:ChunkOverlap must be ≥ 0 and < Rag:ChunkSize")
    .Validate(o => o.RrfK > 0, "Rag:RrfK must be > 0")
    .Validate(o => o.VecTopK >= 1 && o.FtsTopK >= 1 && o.FinalTopN >= 1, "Rag:VecTopK/FtsTopK/FinalTopN must be ≥ 1")
    .Validate(o => o.FinalTopNMax >= o.FinalTopN, "Rag:FinalTopNMax must be ≥ Rag:FinalTopN")
    .Validate(o => string.IsNullOrWhiteSpace(o.GlobalLibraryRoot)
            || Directory.Exists(Environment.ExpandEnvironmentVariables(o.GlobalLibraryRoot)),
        "Rag:GlobalLibraryRoot is set but the directory does not exist")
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

// Phase 4: RAG. The PDF extractor, the indexing queue store, and the injection detector are always
// registered (cheap, no model) so document registration + the jobs API work. The embedder, indexer,
// and SignalR notifier register only when an embedding model is configured (§4.11) so non-RAG
// deployments are unaffected.
builder.Services.AddSingleton<IPdfExtractor, PdfPigExtractor>();
builder.Services.AddSingleton<EmbeddingJobStore>();
builder.Services.AddSingleton<SuspiciousContentDetector>();

var ragEnabled = !string.IsNullOrWhiteSpace(builder.Configuration["Rag:EmbeddingModelPath"]);
if (ragEnabled)
{
    builder.Services.AddSingleton<OnnxEmbedder>();
    builder.Services.AddSingleton<IEmbedder>(sp => sp.GetRequiredService<OnnxEmbedder>());
    builder.Services.AddSingleton<ITokenizer>(sp => sp.GetRequiredService<OnnxEmbedder>());
    builder.Services.AddSingleton<IIndexingNotifier, AuditorCopilot.Backend.Services.SignalRIndexingNotifier>();
    builder.Services.AddHostedService<IndexingService>();
}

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

// ── Phase 5: gateway resolver + BYO-key custody + PII masking + skills + offline probe ──

// Secret store for BYO-key custody (D67): OS credential store (DPAPI/Keychain), file fallback on CI.
builder.Services.AddSingleton<ISecretStore>(sp =>
    SecretStoreFactory.Create(sp.GetService<ILoggerFactory>()));

// Per-provider gateway factories (D61): each is built lazily by the resolver, only when a preset
// references it AND its key resolves (order: credential store → env → config). A missing key throws a
// clear ConfigurationException naming the missing credential — surfaced to the UI, not a 500.
builder.Services.AddSingleton<ILlmGatewayProviderFactory>(sp =>
    new LlmGatewayProviderFactory("anthropic", () =>
    {
        var key = SecretStoreFactory.ResolveKey(
            sp.GetRequiredService<ISecretStore>(), "anthropic",
            ["AUDITORCOPILOT_LLM_APIKEY"],
            builder.Configuration["AUDITORCOPILOT_LLM_APIKEY"])
            ?? throw new ConfigurationException(
                "No Anthropic API key configured. Set it via Settings → API key, or AUDITORCOPILOT_LLM_APIKEY.");
        var client = new AnthropicClient(new Anthropic.Core.ClientOptions { ApiKey = key });
        return new AnthropicLlmGateway(client,
            sp.GetRequiredService<IOptions<LlmOptions>>(),
            sp.GetRequiredService<ILogger<AnthropicLlmGateway>>());
    }));
builder.Services.AddSingleton<ILlmGatewayProviderFactory>(sp =>
    new LlmGatewayProviderFactory("gemini", () =>
    {
        var key = SecretStoreFactory.ResolveKey(
            sp.GetRequiredService<ISecretStore>(), "gemini",
            ["AUDITORCOPILOT_GEMINI_APIKEY", "AUDITORCOPILOT_LLM_APIKEY"],
            builder.Configuration["AUDITORCOPILOT_GEMINI_APIKEY"] ?? builder.Configuration["AUDITORCOPILOT_LLM_APIKEY"])
            ?? throw new ConfigurationException(
                "No Gemini API key configured. Set it via Settings → API key, or AUDITORCOPILOT_GEMINI_APIKEY.");
        return new GeminiLlmGateway(key,
            sp.GetRequiredService<IOptions<LlmOptions>>(),
            sp.GetRequiredService<ILogger<GeminiLlmGateway>>());
    }));
builder.Services.AddSingleton<ILlmGatewayResolver, LlmGatewayResolver>();

// Optional pre-egress PII masker (D68): off by default → the NoOp pass-through is injected.
if (builder.Configuration.GetValue<bool>("Security:PiiMasking:Enabled"))
    builder.Services.AddSingleton<IPiiMasker, RegexPiiMasker>();
else
    builder.Services.AddSingleton<IPiiMasker, NoOpPiiMasker>();

// Skill registry (D63): scans the firm-global dir + the engagement's skills/ dir, watches for changes.
builder.Services.AddSingleton<SkillRegistry>(sp =>
{
    var skillOpts = sp.GetRequiredService<IOptions<SkillsOptions>>().Value;
    var engRoot = sp.GetRequiredService<IOptions<EngagementOptions>>().Value.RootPath;
    var engagementSkills = string.IsNullOrWhiteSpace(engRoot) ? null : Path.Combine(engRoot, "skills");
    return new SkillRegistry(skillOpts.GlobalDir, engagementSkills, skillOpts.WatchDebounceMs,
        sp.GetRequiredService<ILogger<SkillRegistry>>());
});
builder.Services.AddSingleton<ISkillRegistry>(sp => sp.GetRequiredService<SkillRegistry>());

// Phase 6 (§4.6, D7A): runtime active-engagement switch. The skill registry + RAG index path are the
// engagement-scoped resources re-pointed on switch; ActiveEngagementService owns the registry + state.
builder.Services.AddSingleton<AuditorCopilot.Core.Engagements.IEngagementScopedResource>(
    sp => sp.GetRequiredService<SkillRegistry>());
builder.Services.AddSingleton<AuditorCopilot.Core.Engagements.IEngagementScopedResource, RagIndexRepointer>();
builder.Services.AddSingleton<ActiveEngagementService>(sp =>
{
    var engRoot = sp.GetRequiredService<IOptions<EngagementOptions>>().Value.RootPath;
    var regOpts = sp.GetRequiredService<IOptions<EngagementsOptions>>().Value;
    var registryPath = string.IsNullOrWhiteSpace(regOpts.RegistryPath)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AuditorCopilot", "engagements.json")
        : Environment.ExpandEnvironmentVariables(regOpts.RegistryPath);
    return new ActiveEngagementService(
        engRoot, registryPath,
        sp.GetServices<AuditorCopilot.Core.Engagements.IEngagementScopedResource>(),
        sp.GetRequiredService<RunLockService>(),
        sp.GetRequiredService<ILogger<ActiveEngagementService>>());
});
builder.Services.AddSingleton<AuditorCopilot.Core.Engagements.IActiveEngagement>(
    sp => sp.GetRequiredService<ActiveEngagementService>());

// Proactive offline health probe (D6A): singleton + hosted so the controller can read the latest state.
builder.Services.AddSingleton<LlmHealthService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<LlmHealthService>());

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
// Phase 5: migration v4 adds the audit skill/mode columns (D66).
app.Services.GetRequiredService<MigrationRunner>().Apply();

// Phase 5 (D69): forward run-lock queue position changes to clients as queueStatus events.
{
    var runLock = app.Services.GetRequiredService<RunLockService>();
    var hubCtx = app.Services.GetRequiredService<IHubContext<SessionHub>>();
    runLock.QueuePositionChanged += (rid, pos) =>
        _ = hubCtx.Clients.All.SendAsync(SessionHubEvents.QueueStatus, new { runId = rid, position = pos });
}

// Phase 6 (§4.6, D7A): broadcast engagementChanged so both surfaces refresh files/skills on a switch.
// Constructing the service here also performs the initial registry load + seed at startup.
{
    var active = app.Services.GetRequiredService<ActiveEngagementService>();
    var hubCtx = app.Services.GetRequiredService<IHubContext<SessionHub>>();
    active.Changed += root =>
        _ = hubCtx.Clients.All.SendAsync(SessionHubEvents.EngagementChanged, new { rootPath = root });
}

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
    var script = $"<script>window.__AC_BOOTSTRAP__={{token:\"{ts.Token}\",apiBase:\"{backendScheme}://localhost:{Port}\"}};</script>";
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
