using System.Net;
using System.Text;
using System.Text.Json;
using HelixTool.Core;
using HelixTool.Core.Acquisition;
using HelixTool.Core.AzDO;
using HelixTool.Core.Helix;
using HelixTool.Mcp.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NSubstitute;
using Xunit;

namespace HelixTool.Tests;

[Collection("AzdoTokenEnv")]
public sealed class AcquisitionRedactionRegressionTests
{
    private const string Secret = "SECRET-SAS-SIGNATURE";
    private const string SensitiveUrl = "https://helix.dot.net/api/2019-06-17/jobs/job/workitems/wi/files/output.binlog?sv=2024-01-01&sig=" + Secret;
    private const string HelixJobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";
    private const string WorkItem = "wi";
    private const string SensitiveFileUrl = "https://helix.dot.net/files/artifact.zip?sv=2026-01-01&sig=" + Secret;

    [Theory]
    // Known-safe SAS fields are kept (values validated and re-encoded); sig becomes a fixed marker.
    [InlineData(
        "https://results.blob.core.windows.net/c/a.log?sv=2024-08-04&st=2026-11-30T00%3A00%3A00Z&se=2026-12-01T00:00:00Z&sr=b&sp=r&spr=https%2Chttp&sig=abc%2BSECRET%3D",
        "https://results.blob.core.windows.net/c/a.log?sv=2024-08-04&st=2026-11-30T00%3A00%3A00Z&se=2026-12-01T00%3A00%3A00Z&sr=b&sp=r&spr=https%2Chttp&sig=REDACTED")]
    // Unknown / identity-bearing / free-form params are dropped, never passed through.
    [InlineData(
        "https://helix.dot.net/files/a.log?sv=2024-08-04&token=SECRET&skoid=SECRET&sip=10.0.0.1&rscd=SECRET&sig=SECRET",
        "https://helix.dot.net/files/a.log?sv=2024-08-04&sig=REDACTED&REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?code=SECRET", "https://helix.dot.net/files/a.log?REDACTED")]
    // Allowlisted keys with invalid or smuggled (URL-encoded) values are dropped.
    [InlineData("https://helix.dot.net/files/a.log?sv=SECRET&se=2026-01-01%26sig%3DSECRET", "https://helix.dot.net/files/a.log?REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?sig=&&sv=", "https://helix.dot.net/files/a.log?sig=REDACTED&REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?sp=syntheticsecret&sig=SECRET", "https://helix.dot.net/files/a.log?sig=REDACTED&REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?sp=rr&sig=SECRET", "https://helix.dot.net/files/a.log?sig=REDACTED&REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?sp=wr&sig=SECRET", "https://helix.dot.net/files/a.log?sig=REDACTED&REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?sp=rw&sig=SECRET", "https://helix.dot.net/files/a.log?sp=rw&sig=REDACTED")]
    // Encoded key names are decoded before matching; keys are case-sensitive like Azure SAS.
    [InlineData("https://helix.dot.net/files/a.log?%73ig=SECRET", "https://helix.dot.net/files/a.log?sig=REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log?SV=2024-08-04&SIG=SECRET", "https://helix.dot.net/files/a.log?REDACTED")]
    // Userinfo and fragment are stripped; a '?' inside the fragment is not treated as query.
    [InlineData(
        "https://user:SECRET@results.blob.core.windows.net/c/b%20c.log?sv=2024-08-04&sig=SECRET#frag?sig=SECRET",
        "https://results.blob.core.windows.net/c/b%20c.log?sv=2024-08-04&sig=REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log#SECRET", "https://helix.dot.net/files/a.log")]
    [InlineData("files/a.log?sv=2024-08-04&sig=SECRET&x=SECRET#SECRET", "files/a.log?sv=2024-08-04&sig=REDACTED&REDACTED")]
    [InlineData("https://helix.dot.net/files/a.log", "https://helix.dot.net/files/a.log")]
    public void RedactUrlWithQueryMarker_KeepsOnlyValidatedSafeSasParameters(string input, string expected)
    {
        var redacted = AcquisitionRedaction.RedactUrlWithQueryMarker(input);

        Assert.Equal(expected, redacted);
        Assert.DoesNotContain("SECRET", redacted, StringComparison.Ordinal);
        Assert.Equal(redacted, AcquisitionRedaction.RedactUrlWithQueryMarker(redacted));
    }

    [Theory]
    [InlineData("Failed: https://helix.dot.net:bad/path?sig=SECRET.", "Failed: REDACTED.")]
    [InlineData("Failed: https://[::1/path?sig=SECRET, then stop.", "Failed: REDACTED, then stop.")]
    [InlineData("See <https://helix.dot.net/path?sig=SECRET>.", "See <https://helix.dot.net/path>.")]
    [InlineData("See 'https://helix.dot.net/a'b?sig=SECRET'.", "See 'https://helix.dot.net/a'b'.")]
    public void RedactSensitiveUrls_FailsClosedForMalformedUrlsAndKeepsPunctuation(string input, string expected)
    {
        var redacted = AcquisitionRedaction.RedactSensitiveUrls(input);

        Assert.Equal(expected, redacted);
        Assert.DoesNotContain("SECRET", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelixDirectDownload_AcquisitionError_DoesNotSerializeQueryStringOrSecret()
    {
        using var httpClient = new HttpClient(new FailingHandler(HttpStatusCode.Forbidden));
        var service = new HelixService(Substitute.For<IHelixApiClient>(), httpClient);

        var ex = await Assert.ThrowsAsync<HlxAcquisitionException>(() => service.DownloadFromUrlAsync(SensitiveUrl));

        AssertSerializedErrorIsRedacted(ex.Error);
    }

    [Fact]
    public async Task CliJsonEnvelope_AcquisitionError_DoesNotSerializeQueryStringOrSecret()
    {
        var api = Substitute.For<IAzdoApiClient>();
        api.GetBuildAsync("dnceng-public", "public", 12345, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<AzdoBuild?>(SensitiveAcquisitionException("get_build")));
        var commands = new global::AzdoCommands(new AzdoService(api), Substitute.For<IAzdoTokenAccessor>());

        var (stdout, _, exitCode) = await CaptureConsoleAsync(() => commands.Build("12345", json: true), "--json");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("sig=", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, stdout, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(stdout);
        Assert.False(document.RootElement.GetProperty("ok").GetBoolean());
        AssertSerializedErrorIsRedacted(document.RootElement.GetProperty("error"));
    }

    [Fact]
    public async Task McpStructuredContent_AcquisitionError_DoesNotSerializeQueryStringOrSecret()
    {
        var options = new McpServerOptions().AddAcquisitionErrorFilter();
        var filter = Assert.Single(options.Filters.Request.CallToolFilters);
        var handler = filter((_, _) => throw SensitiveAcquisitionException("download_url"));

        var result = await handler(CreateRequest("helix_download"), CancellationToken.None);

        Assert.True(result.IsError);
        Assert.True(result.StructuredContent.HasValue);
        var serialized = result.StructuredContent.Value.GetRawText();
        Assert.DoesNotContain("sig=", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, serialized, StringComparison.Ordinal);
        AssertSerializedErrorIsRedacted(result.StructuredContent.Value.GetProperty("error"));
    }

    [Fact]
    public async Task HelixServiceFileListing_RedactsSignedQueryFromReturnedUri()
    {
        var api = CreateFileApi(SensitiveFileUrl);
        var service = new HelixService(api, new HttpClient());

        var result = await service.GetWorkItemFilesAsync(HelixJobId, WorkItem);
        var uri = Assert.Single(result).Uri;

        Assert.Equal("https://helix.dot.net/files/artifact.zip?sv=2026-01-01&sig=REDACTED", uri);
        Assert.DoesNotContain(Secret, uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelixCliFilesJson_RedactsSignedQueryFromOutput()
    {
        var api = CreateFileApi(SensitiveFileUrl);
        var service = new HelixService(api, new HttpClient());
        var credentials = Substitute.For<ICredentialStore>();
        var commands = new global::Commands(
            new Lazy<HelixService>(() => service),
            credentials,
            new ChainedHelixTokenAccessor(credentials));

        var (stdout, _, exitCode) = await CaptureConsoleAsync(
            () => commands.Files(HelixJobId, WorkItem, json: true), "--json");

        Assert.Equal(0, exitCode);
        Assert.Contains("sig=REDACTED", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, stdout, StringComparison.Ordinal);
    }

    private static HlxAcquisitionException SensitiveAcquisitionException(string operation) =>
        AcquisitionAssertions.Exception(
            AcquisitionErrorKind.AccessDenied,
            "helix",
            operation,
            new Dictionary<string, object?> { ["url"] = SensitiveUrl },
            httpStatus: 403);

    private static IHelixApiClient CreateFileApi(string link)
    {
        var api = Substitute.For<IHelixApiClient>();
        var file = Substitute.For<IWorkItemFile>();
        file.Name.Returns("artifact.zip");
        file.Link.Returns(link);
        api.ListWorkItemFilesAsync(WorkItem, HelixJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { file });
        return api;
    }

    private static void AssertSerializedErrorIsRedacted(AcquisitionError error)
    {
        var serialized = JsonSerializer.Serialize(error, AcquisitionJsonOptions.Default);
        Assert.DoesNotContain("sig=", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, serialized, StringComparison.Ordinal);
    }

    private static void AssertSerializedErrorIsRedacted(JsonElement error)
    {
        var serialized = error.GetRawText();
        Assert.DoesNotContain("sig=", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, serialized, StringComparison.Ordinal);
    }

    private static RequestContext<CallToolRequestParams> CreateRequest(string toolName)
        => new(
            server: Substitute.For<McpServer>(),
            jsonRpcRequest: new JsonRpcRequest { Method = "tools/call" },
            parameters: new CallToolRequestParams { Name = toolName });

    private static async Task<(string Stdout, string Stderr, int ExitCode)> CaptureConsoleAsync(Func<Task> action, params string[] commandArguments)
    {
        await TestConsoleCapture.Lock.WaitAsync();
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalExitCode = Environment.ExitCode;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Environment.ExitCode = 0;
            Console.SetOut(stdout);
            Console.SetError(stderr);
            await global::CliAcquisitionErrorPipeline.InvokeAsync(_ => action(), commandArguments);
            return (stdout.ToString(), stderr.ToString(), Environment.ExitCode);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            Environment.ExitCode = originalExitCode;
            TestConsoleCapture.Lock.Release();
        }
    }

    private sealed class FailingHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statusCode)
            {
                RequestMessage = request,
                Content = new StringContent("denied", Encoding.UTF8, "text/plain")
            });
    }
}
