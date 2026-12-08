using System.Net;
using Microsoft.AspNetCore.HostFiltering;

namespace HelixTool.Mcp;

/// <summary>
/// HTTP-mode hardening for the MCP server: Host allowlisting (DNS-rebinding defense), Origin
/// validation, refusing to listen on non-loopback addresses without an API key, and the
/// per-request "authenticated via HLX_API_KEY" marker that gates server-side credentials.
/// </summary>
public static class McpHttpSecurity
{
    public const string AllowedHostsEnvVar = "HLX_ALLOWED_HOSTS";
    public const string AllowedOriginsEnvVar = "HLX_ALLOWED_ORIGINS";
    public static readonly IReadOnlyList<string> DefaultAllowedHosts = ["localhost", "127.0.0.1", "[::1]"];

    private const string ApiKeyAuthenticatedItemKey = "hlx.apiKeyAuthenticated";

    /// <summary>True when <see cref="ApiKeyMiddleware"/> validated this request's X-Api-Key.</summary>
    public static bool IsApiKeyAuthenticated(HttpContext? context)
        => context is not null
            && context.Items.TryGetValue(ApiKeyAuthenticatedItemKey, out var value)
            && value is true;

    internal static void MarkApiKeyAuthenticated(HttpContext context)
        => context.Items[ApiKeyAuthenticatedItemKey] = true;

    /// <summary>
    /// Allowed Host header values. Precedence: <c>HLX_ALLOWED_HOSTS</c> (comma or semicolon
    /// separated), then the standard ASP.NET Core <c>AllowedHosts</c> setting, then loopback only.
    /// </summary>
    public static IReadOnlyList<string> ResolveAllowedHosts(IConfiguration configuration)
    {
        var configured = SplitList(configuration[AllowedHostsEnvVar]);
        if (configured.Count > 0)
            return configured;
        configured = SplitList(configuration["AllowedHosts"]);
        return configured.Count > 0 ? configured : DefaultAllowedHosts;
    }

    /// <summary>Allowed Origin header values from <c>HLX_ALLOWED_ORIGINS</c>; empty by default.</summary>
    public static IReadOnlySet<string> ResolveAllowedOrigins(IConfiguration configuration)
        => new HashSet<string>(
            SplitList(configuration[AllowedOriginsEnvVar]).Select(NormalizeOrigin),
            StringComparer.OrdinalIgnoreCase);

    public static IServiceCollection AddMcpHostFiltering(this IServiceCollection services)
    {
        services.AddOptions<HostFilteringOptions>()
            .Configure<IConfiguration>((options, configuration) =>
                options.AllowedHosts = ResolveAllowedHosts(configuration).ToList());
        return services;
    }

    /// <summary>Rejects disallowed Host headers (400) and disallowed Origin headers (403).</summary>
    public static IApplicationBuilder UseMcpRequestValidation(this IApplicationBuilder app)
    {
        app.UseHostFiltering();
        var allowedOrigins = ResolveAllowedOrigins(app.ApplicationServices.GetRequiredService<IConfiguration>());
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("Origin", out var origin)
                && !allowedOrigins.Contains(NormalizeOrigin(origin.ToString())))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync(
                    $"Origin not allowed. Add it to {AllowedOriginsEnvVar} to permit browser-based clients.");
                return;
            }

            await next(context);
        });
        return app;
    }

    /// <summary>
    /// Fails fast when the server would listen on a non-loopback address without HLX_API_KEY.
    /// Considers <c>urls</c> (ASPNETCORE_URLS / DOTNET_URLS / --urls), <c>http_ports</c>/<c>https_ports</c>
    /// (ASPNETCORE_HTTP_PORTS / ASPNETCORE_HTTPS_PORTS, which bind all interfaces), and
    /// <c>Kestrel:Endpoints:*:Url</c>. Returns the non-loopback endpoints found.
    /// </summary>
    public static IReadOnlyList<string> EnsureSafeListenConfiguration(IConfiguration configuration, bool apiKeyConfigured)
    {
        var nonLoopback = GetConfiguredListenUrls(configuration).Where(u => !IsLoopbackListenUrl(u)).ToList();
        if (nonLoopback.Count > 0 && !apiKeyConfigured)
        {
            throw new InvalidOperationException(
                $"Refusing to start: the HTTP MCP server is configured to listen on a non-loopback address " +
                $"({string.Join(", ", nonLoopback)}) but {ApiKeyMiddleware.EnvVarName} is not set. " +
                $"Set {ApiKeyMiddleware.EnvVarName} (clients send it in the {ApiKeyMiddleware.HeaderName} header) " +
                "or listen only on localhost/127.0.0.1/[::1]. Containers that bind 0.0.0.0 must set " +
                $"{ApiKeyMiddleware.EnvVarName}, and {AllowedHostsEnvVar} to the hostname(s) clients use.");
        }

        return nonLoopback;
    }

    internal static IEnumerable<string> GetConfiguredListenUrls(IConfiguration configuration)
    {
        foreach (var url in SplitList(configuration["urls"]))
            yield return url;
        foreach (var port in SplitList(configuration["http_ports"]))
            yield return $"http://*:{port}";
        foreach (var port in SplitList(configuration["https_ports"]))
            yield return $"https://*:{port}";
        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = endpoint["Url"];
            if (!string.IsNullOrWhiteSpace(url))
                yield return url.Trim();
        }
    }

    internal static bool IsLoopbackListenUrl(string url)
    {
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        var authority = schemeEnd >= 0 ? url[(schemeEnd + 3)..] : url;
        if (authority.StartsWith("unix:", StringComparison.OrdinalIgnoreCase)
            || authority.StartsWith("pipe:", StringComparison.OrdinalIgnoreCase))
            return true;

        var slash = authority.IndexOf('/');
        if (slash >= 0)
            authority = authority[..slash];

        string host;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            host = close > 0 ? authority[1..close] : authority;
        }
        else
        {
            var colon = authority.LastIndexOf(':');
            host = colon >= 0 ? authority[..colon] : authority;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }

    private static string NormalizeOrigin(string origin) => origin.Trim().TrimEnd('/');

    private static List<string> SplitList(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
