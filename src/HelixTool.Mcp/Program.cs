using HelixTool.Core;
using HelixTool.Core.Cache;
using HelixTool.Core.Helix;
using HelixTool.Core.AzDO;
using HelixTool.Mcp;
using HelixTool.Mcp.Tools;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

HelixToolUserAgent.Initialize(Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0");

var builder = WebApplication.CreateBuilder(args);

// HTTP hardening: never expose a credential-bearing server on the network without an API key,
// and only accept loopback Host headers (DNS-rebinding defense) unless HLX_ALLOWED_HOSTS says otherwise.
var apiKeyConfigured = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ApiKeyMiddleware.EnvVarName));
var nonLoopbackEndpoints = McpHttpSecurity.EnsureSafeListenConfiguration(builder.Configuration, apiKeyConfigured);
if (nonLoopbackEndpoints.Count > 0
    && string.IsNullOrWhiteSpace(builder.Configuration[McpHttpSecurity.AllowedHostsEnvVar])
    && string.IsNullOrWhiteSpace(builder.Configuration["AllowedHosts"]))
{
    Console.Error.WriteLine(
        $"warning: listening on {string.Join(", ", nonLoopbackEndpoints)} but only loopback Host headers are allowed. " +
        $"Set {McpHttpSecurity.AllowedHostsEnvVar} to the hostname(s) clients use.");
}
builder.Services.AddMcpHostFiltering();

// Named HttpClients via IHttpClientFactory — avoids socket exhaustion, enables timeout config
builder.Services.AddHttpClient("HelixDownload", c =>
{
    c.Timeout = TimeSpan.FromMinutes(5);
    HelixToolUserAgent.Apply(c);
});
builder.Services.AddHttpClient("AzDO", c =>
{
    c.Timeout = TimeSpan.FromMinutes(5);
    HelixToolUserAgent.Apply(c);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
// helix_download url=...: redirects are followed manually by HelixService so each hop is
// validated against the Helix file-host allowlist (no blind SSRF via redirects).
builder.Services.AddHttpClient("HelixUrlDownload", c =>
{
    c.Timeout = TimeSpan.FromMinutes(5);
    HelixToolUserAgent.Apply(c);
}).ConfigurePrimaryHttpMessageHandler(HelixUrlDownloadHandler.Create);

// HttpContext accessor for per-request token resolution
builder.Services.AddHttpContextAccessor();

// Token accessor reads from Authorization header; falls back to env var only for API-key-authenticated requests
builder.Services.AddScoped<IHelixTokenAccessor, HttpContextHelixTokenAccessor>();

// Factories are singleton — create instances on demand
builder.Services.AddSingleton<IHelixApiClientFactory>(sp =>
    new HelixApiClientFactory(sp.GetRequiredService<IHttpClientFactory>().CreateClient("HelixDownload")));
builder.Services.AddSingleton<ICacheStoreFactory, CacheStoreFactory>();

var mcpEvalSnapshotDir = Environment.GetEnvironmentVariable("HLX_EVAL_SNAPSHOT");
if (!string.IsNullOrEmpty(mcpEvalSnapshotDir))
{
    var resolvedSnapshot = Path.GetFullPath(mcpEvalSnapshotDir);
    var azdoPartition = EvalSnapshotAzdoPartitionSelector.Select(resolvedSnapshot);
    var evalOptions = new CacheOptions
    {
        CacheRoot = resolvedSnapshot,
        EvalMode = true,
        CacheRootHash = null,
        AuthTokenHash = azdoPartition.AuthTokenHash,
    };
    // In eval mode all scoped services use the fixed eval options and offline stubs.
    builder.Services.AddEvalModeCore(evalOptions, ServiceLifetime.Scoped);
}
else
{
// CacheOptions is scoped — computed per-request from token accessor
builder.Services.AddScoped<CacheOptions>(sp =>
{
    var token = sp.GetRequiredService<IHelixTokenAccessor>().GetAccessToken();
    var opts = new CacheOptions
    {
        CacheRootHash = CacheOptions.ComputeTokenHash(token)
    };
    var maxStr = Environment.GetEnvironmentVariable("HLX_CACHE_MAX_SIZE_MB");
    if (int.TryParse(maxStr, out var mb))
        opts = opts with { MaxSizeBytes = (long)mb * 1024 * 1024 };
    return opts;
});

// ICacheStore is scoped — resolved via factory for auth-context isolation
builder.Services.AddScoped<ICacheStore>(sp =>
{
    var factory = sp.GetRequiredService<ICacheStoreFactory>();
    var options = sp.GetRequiredService<CacheOptions>();
    return factory.GetOrCreate(options);
});

// IHelixApiClient is scoped — per-request with per-client token, wrapped with caching
builder.Services.AddScoped<IHelixApiClient>(sp =>
{
    var token = sp.GetRequiredService<IHelixTokenAccessor>().GetAccessToken();
    var clientFactory = sp.GetRequiredService<IHelixApiClientFactory>();
    var raw = clientFactory.Create(token);
    var cache = sp.GetRequiredService<ICacheStore>();
    var options = sp.GetRequiredService<CacheOptions>();
    return new CachingHelixApiClient(raw, cache, options);
});

// AzDO services — singleton token accessor, scoped API client with caching decorator
// The shared server AzDO credential is only used for requests authenticated via HLX_API_KEY.
builder.Services.AddSingleton<AzCliAzdoTokenAccessor>();
builder.Services.AddScoped<IAzdoTokenAccessor>(sp =>
    new ApiKeyGatedAzdoTokenAccessor(
        sp.GetRequiredService<AzCliAzdoTokenAccessor>(),
        sp.GetRequiredService<IHttpContextAccessor>()));
builder.Services.AddScoped<AzdoApiClient>(sp =>
    new AzdoApiClient(
        sp.GetRequiredService<IHttpClientFactory>().CreateClient("AzDO"),
        sp.GetRequiredService<IAzdoTokenAccessor>(),
        sp.GetRequiredService<CacheOptions>()));
builder.Services.AddScoped<IAzdoApiClient>(sp =>
    new CachingAzdoApiClient(
        sp.GetRequiredService<AzdoApiClient>(),
        sp.GetRequiredService<ICacheStore>(),
        sp.GetRequiredService<CacheOptions>(),
        sp.GetRequiredService<IAzdoTokenAccessor>()));
builder.Services.AddScoped<IAzdoAcquisitionFailureRecorder>(sp =>
    new CachingAzdoAcquisitionFailureRecorder(
        sp.GetRequiredService<ICacheStore>(),
        sp.GetRequiredService<CacheOptions>()));
// HelixService in normal mode — direct URL downloads use the no-auto-redirect client.
builder.Services.AddScoped<HelixService>(sp =>
    new HelixService(
        sp.GetRequiredService<IHelixApiClient>(),
        sp.GetRequiredService<IHttpClientFactory>().CreateClient("HelixUrlDownload")));
}

// Inject IHelixApiClient so GetHelixJobsAsync can use the canonical Helix-side Job.ListAsync(source) path (#92)
builder.Services.AddScoped<AzdoService>(sp =>
new AzdoService(
    sp.GetRequiredService<IAzdoApiClient>(),
    sp.GetRequiredService<IHelixApiClient>(),
    sp.GetRequiredService<IAzdoAcquisitionFailureRecorder>(),
    sp.GetRequiredService<CacheOptions>()));

// Shared evidence delivery store (P0-1 design 2.1a): materializes oversized tool payloads into the
// per-user cache delivery directory and backs hlx_read_evidence. Scoped to match CacheOptions'
// per-request auth-context partitioning.
builder.Services.AddScoped<HelixTool.Core.Delivery.IEvidenceDeliveryStore>(sp =>
    new HelixTool.Core.Delivery.FileEvidenceDeliveryStore(sp.GetRequiredService<CacheOptions>()));
builder.Services.AddScoped<AzdoDownloadService>();

builder.Services
    .AddMcpServer(options =>
    {
        var serverVersion = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        options.ServerInfo = new() { Name = "hlx", Version = serverVersion };

        options.AddBindingErrorFilter();
        // Stage B: did-you-mean filter — runs after alias normalization, before SDK dispatch.
        // Intercepts unknown params with structured McpException + Levenshtein hints.
        // Stage A's UnmappedMemberHandling.Disallow (below) remains as defense-in-depth.
        options.AddUnknownParameterFilter(typeof(HelixMcpTools).Assembly);
        options.AddAcquisitionErrorFilter();
    })
    .WithHttpTransport(options =>
    {
        // Explicit, not inherited: SDK 2.x flipped this default (stateful in 1.4.0).
        // Our DI is per-request scoped and we issue no server-to-client requests, so
        // sessions buy us nothing. Escape hatch if a down-level client ever needs one:
        // HttpServerSessionMode.StatefulForInitializeClients (not `Stateless = false`,
        // which selects Stateful and refuses current clients with -32022).
        options.SessionMode = HttpServerSessionMode.Stateless;
    })
    .WithToolsFromAssembly(typeof(HelixMcpTools).Assembly, McpPresentationBudget.ProductionToolJsonOptions)
    .WithResourcesFromAssembly(typeof(HelixMcpTools).Assembly);

var app = builder.Build();
app.UseMcpRequestValidation();
app.UseApiKeyAuthIfConfigured();
app.MapMcp();
app.Run();

// Test seam (ASP.NET Core minimal-API convention): top-level statements compile to an
// internal `Program` class, which WebApplicationFactory<TEntryPoint> cannot reference from
// another assembly. This partial declaration only widens that generated class's accessibility
// — it adds no members and changes no behavior — so integration tests can boot this exact
// host and assert against its real service registrations (see HttpTransportSessionModeTests).
public partial class Program;
