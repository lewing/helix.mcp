using System.Net;
using HelixTool.Core.AzDO;
using HelixTool.Mcp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Xunit;

namespace HelixTool.Tests;

/// <summary>
/// HTTP MCP hardening: Host/Origin validation on the real Program.cs pipeline, the non-loopback
/// startup guard, and API-key gating of the shared AzDO credential. Mutates HLX_API_KEY, so it
/// shares the non-parallel <c>AzdoTokenEnv</c> collection.
/// </summary>
[Collection("AzdoTokenEnv")]
public class McpHttpSecurityTests
{
    private const string TestApiKey = "mcp-http-security-test-key";

    private sealed class SecuredFactory(Dictionary<string, string?> settings) : WebApplicationFactory<Program>
    {
        private readonly string? _originalApiKey = SetApiKey();

        private static string? SetApiKey()
        {
            var original = Environment.GetEnvironmentVariable(ApiKeyMiddleware.EnvVarName);
            Environment.SetEnvironmentVariable(ApiKeyMiddleware.EnvVarName, TestApiKey);
            return original;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
        }

        protected override void Dispose(bool disposing)
        {
            try { base.Dispose(disposing); }
            finally { Environment.SetEnvironmentVariable(ApiKeyMiddleware.EnvVarName, _originalApiKey); }
        }
    }

    private static async Task<HttpStatusCode> SendAsync(
        SecuredFactory factory, string? host = null, string? origin = null)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add(ApiKeyMiddleware.HeaderName, TestApiKey);
        if (host is not null)
            request.Headers.Host = host;
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task DefaultHostAllowlist_RejectsRebindingHost()
    {
        using var factory = new SecuredFactory([]);

        Assert.NotEqual(HttpStatusCode.BadRequest, await SendAsync(factory, host: "localhost"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(factory, host: "attacker.example.com"));
    }

    [Fact]
    public async Task ConfiguredAllowedHosts_PermitsContainerHostname()
    {
        using var factory = new SecuredFactory(new() { [McpHttpSecurity.AllowedHostsEnvVar] = "hlx.internal,localhost" });

        Assert.NotEqual(HttpStatusCode.BadRequest, await SendAsync(factory, host: "hlx.internal"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(factory, host: "attacker.example.com"));
    }

    [Fact]
    public async Task Origin_RejectedUnlessAllowlisted()
    {
        using (var factory = new SecuredFactory([]))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(factory, origin: "https://attacker.example"));
            Assert.NotEqual(HttpStatusCode.Forbidden, await SendAsync(factory));
        }

        using (var factory = new SecuredFactory(new() { [McpHttpSecurity.AllowedOriginsEnvVar] = "https://ok.example/" }))
        {
            Assert.NotEqual(HttpStatusCode.Forbidden, await SendAsync(factory, origin: "https://ok.example"));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(factory, origin: "https://attacker.example"));
        }
    }

    [Theory]
    [InlineData("urls", "http://0.0.0.0:5000")]
    [InlineData("urls", "http://localhost:5000;http://*:5001")]
    [InlineData("urls", "http://+:5000")]
    [InlineData("urls", "http://[::]:5000")]
    [InlineData("urls", "http://10.1.2.3:5000")]
    [InlineData("http_ports", "8080")]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:5000")]
    public void EnsureSafeListenConfiguration_NonLoopbackWithoutApiKey_Throws(string key, string value)
    {
        var configuration = Config(key, value);

        var ex = Assert.Throws<InvalidOperationException>(
            () => McpHttpSecurity.EnsureSafeListenConfiguration(configuration, apiKeyConfigured: false));
        Assert.Contains(ApiKeyMiddleware.EnvVarName, ex.Message, StringComparison.Ordinal);

        Assert.NotEmpty(McpHttpSecurity.EnsureSafeListenConfiguration(configuration, apiKeyConfigured: true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://localhost:5000")]
    [InlineData("http://127.0.0.1:5000;https://[::1]:5001")]
    public void EnsureSafeListenConfiguration_LoopbackWithoutApiKey_Allowed(string? urls)
    {
        Assert.Empty(McpHttpSecurity.EnsureSafeListenConfiguration(Config("urls", urls), apiKeyConfigured: false));
    }

    [Fact]
    public async Task GatedAzdoAccessor_UsesServerCredentialOnlyForApiKeyAuthenticatedRequests()
    {
        var inner = Substitute.For<IAzdoTokenAccessor>();
        var credential = new AzdoCredential("server-token", "Bearer", "test");
        inner.GetAccessTokenAsync(Arg.Any<CancellationToken>()).Returns(credential);
        var contextAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var gated = new ApiKeyGatedAzdoTokenAccessor(inner, contextAccessor);

        Assert.Null(await gated.GetAccessTokenAsync());
        Assert.False((await gated.AuthStatusAsync()).IsAuthenticated);
        gated.InvalidateCachedCredential();
        await inner.DidNotReceive().GetAccessTokenAsync(Arg.Any<CancellationToken>());
        await inner.DidNotReceive().AuthStatusAsync(Arg.Any<CancellationToken>());
        inner.DidNotReceive().InvalidateCachedCredential();

        var context = contextAccessor.HttpContext!;
        context.Request.Headers[ApiKeyMiddleware.HeaderName] = TestApiKey;
        await new ApiKeyMiddleware(_ => Task.CompletedTask, TestApiKey).InvokeAsync(context);

        Assert.Same(credential, await gated.GetAccessTokenAsync());
    }

    private static IConfiguration Config(string key, string? value)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();
}
