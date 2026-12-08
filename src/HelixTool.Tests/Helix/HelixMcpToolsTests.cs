using System.ComponentModel;
using System.Text.Json;
using HelixTool.Core;
using HelixTool.Core.Helix;
using HelixTool.Mcp.Tools;
using ModelContextProtocol;
using NSubstitute;
using Xunit;

namespace HelixTool.Tests;

public class HelixMcpToolsTests
{
    private const string ValidJobId = "d1f9a7c3-2b4e-4f8a-9c0d-e5f6a7b8c9d0";

    private readonly IHelixApiClient _mockApi;
    private readonly HelixService _svc;
    private readonly HelixMcpTools _tools;

    public HelixMcpToolsTests()
    {
        _mockApi = Substitute.For<IHelixApiClient>();
        _svc = new HelixService(_mockApi, new HttpClient());
        _tools = new HelixMcpTools(_svc, Substitute.For<IHelixTokenAccessor>());
    }

    // --- Status tests ---

    [Fact]
    public async Task Status_ReturnsValidJsonWithExpectedStructure()
    {
        ArrangeJobWithWorkItems();

        var result = await _tools.Status(ValidJobId);

        Assert.Equal("test-job", result.Job.Name);
        Assert.Equal("windows.10.amd64", result.Job.QueueId);
        Assert.Equal(2, result.TotalWorkItems);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(1, result.PassedCount);
    }

    [Fact]
    public async Task Status_FailedItems_IncludeExitCodeStateAndMachine()
    {
        ArrangeJobWithWorkItems();

        var result = await _tools.Status(ValidJobId);

        Assert.NotNull(result.Failed);
        Assert.Single(result.Failed);
        var item = result.Failed[0];
        Assert.Equal("workitem-bad", item.Name);
        Assert.Equal(1, item.ExitCode);
        Assert.Equal("Finished", item.State);
        Assert.Equal("helix-linux-03", item.MachineName);
    }

    [Fact]
    public async Task Status_DefaultFilter_ShowsOnlyFailed()
    {
        ArrangeJobWithWorkItems();

        // Default filter is "failed" — passed items should be excluded
        var result = await _tools.Status(ValidJobId);

        Assert.Null(result.Passed);
        Assert.NotNull(result.Failed);
        Assert.True(result.Failed.Count > 0);

        // Explicit "failed" filter should behave identically
        var explicitResult = await _tools.Status(ValidJobId, filter: "failed");
        Assert.Null(explicitResult.Passed);
    }

    [Fact]
    public async Task Status_FilterAll_PassedIncludesItems()
    {
        ArrangeJobWithWorkItems();

        var result = await _tools.Status(ValidJobId, filter: "all");

        Assert.NotNull(result.Passed);
        Assert.Single(result.Passed);
        Assert.Equal("workitem-ok", result.Passed[0].Name);
    }

    [Fact]
    public async Task Status_FilterPassed_FailedIsNull()
    {
        ArrangeJobWithWorkItems();

        var result = await _tools.Status(ValidJobId, filter: "passed");

        Assert.Null(result.Failed);
        Assert.NotNull(result.Passed);
        Assert.True(result.Passed.Count > 0);
    }

    [Fact]
    public async Task Status_FilterPassed_IncludesPassedItems()
    {
        ArrangeJobWithWorkItems();

        var result = await _tools.Status(ValidJobId, filter: "passed");

        Assert.NotNull(result.Passed);
        Assert.Single(result.Passed);
        var item = result.Passed[0];
        Assert.Equal("workitem-ok", item.Name);
        Assert.Equal(0, item.ExitCode);
        Assert.Equal("Finished", item.State);
        Assert.Equal("helix-win-01", item.MachineName);
    }

    [Fact]
    public async Task Status_FilterCaseInsensitive()
    {
        ArrangeJobWithWorkItems();

        var result = await _tools.Status(ValidJobId, filter: "ALL");

        Assert.NotNull(result.Failed);
        Assert.True(result.Failed.Count > 0);
        Assert.NotNull(result.Passed);
        Assert.True(result.Passed.Count > 0);
    }

    [Fact]
    public async Task Status_InvalidFilter_ThrowsMcpException()
    {
        ArrangeJobWithWorkItems();

        await Assert.ThrowsAsync<McpException>(() => _tools.Status(ValidJobId, filter: "invalid"));
    }

    // --- FormatDuration tested through Status output ---

    [Fact]
    public async Task Status_DurationSeconds_FormatsAsSeconds()
    {
        ArrangeJobWithSingleWorkItem(exitCode: 1,
            started: new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero),
            finished: new DateTimeOffset(2025, 7, 18, 10, 0, 45, TimeSpan.Zero));

        var result = await _tools.Status(ValidJobId);

        Assert.Equal("45s", result.Failed![0].Duration);
    }

    [Fact]
    public async Task Status_DurationMinutesAndSeconds_FormatsAsMinutesSeconds()
    {
        ArrangeJobWithSingleWorkItem(exitCode: 1,
            started: new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero),
            finished: new DateTimeOffset(2025, 7, 18, 10, 2, 34, TimeSpan.Zero));

        var result = await _tools.Status(ValidJobId);

        Assert.Equal("2m 34s", result.Failed![0].Duration);
    }

    [Fact]
    public async Task Status_DurationExactMinutes_FormatsWithoutSeconds()
    {
        ArrangeJobWithSingleWorkItem(exitCode: 1,
            started: new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero),
            finished: new DateTimeOffset(2025, 7, 18, 10, 5, 0, TimeSpan.Zero));

        var result = await _tools.Status(ValidJobId);

        Assert.Equal("5m", result.Failed![0].Duration);
    }

    [Fact]
    public async Task Status_DurationHoursAndMinutes_FormatsAsHoursMinutes()
    {
        ArrangeJobWithSingleWorkItem(exitCode: 1,
            started: new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero),
            finished: new DateTimeOffset(2025, 7, 18, 11, 15, 0, TimeSpan.Zero));

        var result = await _tools.Status(ValidJobId);

        Assert.Equal("1h 15m", result.Failed![0].Duration);
    }

    [Fact]
    public async Task Status_DurationExactHours_FormatsWithoutMinutes()
    {
        ArrangeJobWithSingleWorkItem(exitCode: 1,
            started: new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero),
            finished: new DateTimeOffset(2025, 7, 18, 12, 0, 0, TimeSpan.Zero));

        var result = await _tools.Status(ValidJobId);

        Assert.Equal("2h", result.Failed![0].Duration);
    }

    [Fact]
    public async Task Status_NoDuration_ReturnsNull()
    {
        ArrangeJobWithSingleWorkItem(exitCode: 1, started: null, finished: null);

        var result = await _tools.Status(ValidJobId);

        Assert.Null(result.Failed![0].Duration);
    }

    // --- Files tests ---

    [Fact]
    public async Task Files_ReturnsValidJsonWithFileTags()
    {
        var f1 = Substitute.For<IWorkItemFile>();
        f1.Name.Returns("build.binlog");
        f1.Link.Returns("https://helix.dot.net/files/build.binlog");
        var f2 = Substitute.For<IWorkItemFile>();
        f2.Name.Returns("results.trx");
        f2.Link.Returns("https://helix.dot.net/files/results.trx");
        var f3 = Substitute.For<IWorkItemFile>();
        f3.Name.Returns("output.txt");
        f3.Link.Returns("https://helix.dot.net/files/output.txt");

        _mockApi.ListWorkItemFilesAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { f1, f2, f3 });

        var result = await _tools.Files(ValidJobId, "wi1");

        Assert.Single(result.Binlogs);
        Assert.Equal("build.binlog", result.Binlogs[0].Name);

        Assert.Single(result.TestResults);
        Assert.Equal("results.trx", result.TestResults[0].Name);

        Assert.Single(result.Other);
        Assert.Equal("output.txt", result.Other[0].Name);
    }

    [Fact]
    public async Task Files_IncludesNameAndUri()
    {
        var f = Substitute.For<IWorkItemFile>();
        f.Name.Returns("artifact.zip");
        f.Link.Returns("https://helix.dot.net/files/artifact.zip");

        _mockApi.ListWorkItemFilesAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { f });

        var result = await _tools.Files(ValidJobId, "wi1");
        var item = result.Other[0];

        Assert.Equal("artifact.zip", item.Name);
        Assert.Equal("https://helix.dot.net/files/artifact.zip", item.Uri);
    }

    [Fact]
    public async Task Files_RedactsSignedQueryFromReturnedUri()
    {
        const string token = "SECRET-SAS-SIGNATURE";
        const string signedUrl = "https://helix.dot.net/files/artifact.zip?sv=2026-01-01&sig=" + token;
        var f = Substitute.For<IWorkItemFile>();
        f.Name.Returns("artifact.zip");
        f.Link.Returns(signedUrl);

        _mockApi.ListWorkItemFilesAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { f });

        var result = await _tools.Files(ValidJobId, "wi1");
        var serialized = JsonSerializer.Serialize(result);

        Assert.Equal("https://helix.dot.net/files/artifact.zip?sv=2026-01-01&sig=REDACTED", result.Other[0].Uri);
        Assert.Contains("sig=REDACTED", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(token, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WorkItemDetail_RedactsSignedFileQueryFromReturnedUri()
    {
        const string token = "SECRET-SAS-SIGNATURE";
        const string signedUrl = "https://helix.dot.net/files/output.binlog?sv=2026-01-01&sig=" + token;
        var detail = Substitute.For<IWorkItemDetails>();
        detail.ExitCode.Returns(0);
        detail.State.Returns("Finished");
        _mockApi.GetWorkItemDetailsAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(detail);
        var file = Substitute.For<IWorkItemFile>();
        file.Name.Returns("output.binlog");
        file.Link.Returns(signedUrl);
        _mockApi.ListWorkItemFilesAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { file });

        var result = await _svc.GetWorkItemDetailAsync(ValidJobId, "wi1");
        var serialized = JsonSerializer.Serialize(result);

        Assert.Equal("https://helix.dot.net/files/output.binlog?sv=2026-01-01&sig=REDACTED", Assert.Single(result.Files).Uri);
        Assert.Contains("sig=REDACTED", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(token, serialized, StringComparison.Ordinal);
    }

    // --- Download tests ---

    [Fact]
    public async Task Download_NoMatchingFiles_ThrowsMcpException()
    {
        var f = Substitute.For<IWorkItemFile>();
        f.Name.Returns("output.txt");
        f.Link.Returns("https://helix.dot.net/files/output.txt");

        _mockApi.ListWorkItemFilesAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { f });

        var ex = await Assert.ThrowsAsync<McpException>(() => _tools.Download(ValidJobId, "wi1", "*.binlog"));
        Assert.Contains("*.binlog", ex.Message);
    }

    [Fact]
    public async Task Download_NoFiles_ThrowsMcpException()
    {
        _mockApi.ListWorkItemFilesAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile>());

        await Assert.ThrowsAsync<McpException>(() => _tools.Download(ValidJobId, "wi1", "*"));
    }

    // --- TestResults error surfacing tests (issue #4) ---

    [Fact]
    public async Task TestResults_NoMatchingFiles_ErrorRoutesToNextSteps()
    {
        // Arrange: work item with non-test files only (no .trx or .xml)
        var f = Substitute.For<IWorkItemFile>();
        f.Name.Returns("build.binlog");
        f.Link.Returns("https://helix.dot.net/files/build.binlog");

        _mockApi.ListWorkItemFilesAsync("no-test-wi", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { f });

        var ex = await Assert.ThrowsAsync<McpException>(
            () => _tools.TestResults(ValidJobId, workItem: "no-test-wi"));

        Assert.Contains("no-test-wi", ex.Message);
        Assert.Contains("No structured test-result files found", ex.Message);
        Assert.Contains("azdo_test_runs + azdo_test_results", ex.Message);
        Assert.Contains("helix_search", ex.Message);
        Assert.Contains("helix_ci_guide", ex.Message);
        Assert.Contains("'  Failed' (2 leading spaces)", ex.Message);
    }

    [Fact]
    public async Task TestResults_CrashArtifacts_ErrorRoutesToCrashFocusedLogSearch()
    {
        var dmp = Substitute.For<IWorkItemFile>();
        dmp.Name.Returns("core.1234");
        dmp.Link.Returns("https://helix.dot.net/files/core.1234");
        var log = Substitute.For<IWorkItemFile>();
        log.Name.Returns("console.log");
        log.Link.Returns("https://helix.dot.net/files/console.log");

        _mockApi.ListWorkItemFilesAsync("crash-wi", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { dmp, log });

        var ex = await Assert.ThrowsAsync<McpException>(
            () => _tools.TestResults(ValidJobId, workItem: "crash-wi"));

        Assert.Contains("Crash artifacts detected", ex.Message);
        Assert.Contains("exit code", ex.Message);
        Assert.Contains("SIGABRT", ex.Message);
    }

    [Fact]
    public async Task TestResults_EmptyFileList_ErrorContainsClearRoutingMessage()
    {
        _mockApi.ListWorkItemFilesAsync("empty-wi", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile>());

        var ex = await Assert.ThrowsAsync<McpException>(
            () => _tools.TestResults(ValidJobId, workItem: "empty-wi"));

        Assert.Contains("empty-wi", ex.Message);
        Assert.Contains("The work item has no uploaded files", ex.Message);
        Assert.Contains("Helix-hosted structured results are absent or not expected for many repos", ex.Message);
    }

    [Fact]
    public async Task TestResults_MissingWorkItem_ThrowsMcpException()
    {
        // workItem is null and jobId is a plain GUID (no URL to extract from)
        var ex = await Assert.ThrowsAsync<McpException>(
            () => _tools.TestResults(ValidJobId, workItem: null));
        Assert.Contains("Work item name is required", ex.Message);
    }

    [Fact]
    public async Task TestResults_EmptyWorkItem_ThrowsMcpException()
    {
        var ex = await Assert.ThrowsAsync<McpException>(
            () => _tools.TestResults(ValidJobId, workItem: ""));
        Assert.Contains("Work item name is required", ex.Message);
    }

    [Fact]
    public void SearchLog_Description_ExplainsRemoteFirstRepoSpecificSelection()
    {
        var description = GetMethodDescription<HelixMcpTools>(nameof(HelixMcpTools.SearchLog));

        Assert.Contains("case-insensitive", description);
        Assert.Contains("console log", description);
        Assert.Contains("uploaded file", description);
    }

    [Fact]
    public void TestResults_Description_ExplainsTrxParsingScope()
    {
        var description = GetMethodDescription<HelixMcpTools>(nameof(HelixMcpTools.TestResults));

        Assert.Contains("TRX/xUnit XML", description);
        Assert.Contains("Niche", description);
        Assert.Contains("azdo_test_results", description);
    }

    [Fact]
    public void CiGuide_Description_PromotesGuideAsEarlyEntryPoint()
    {
        var description = GetMethodDescription<CiKnowledgeTool>(nameof(CiKnowledgeTool.GetGuide));

        // Repo-specific org details are covered in CiKnowledgeServiceTests response-content assertions.
        Assert.Contains("Repo-specific CI guidance", description);
    }

    // --- FindFiles tests ---

    [Fact]
    public async Task FindFiles_ReturnsValidJsonWithScanResults()
    {
        var wi1 = Substitute.For<IWorkItemSummary>();
        wi1.Name.Returns("wi-with-trx");

        _mockApi.ListWorkItemsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemSummary> { wi1 });

        var trxFile = Substitute.For<IWorkItemFile>();
        trxFile.Name.Returns("results.trx");
        trxFile.Link.Returns("https://helix.dot.net/files/results.trx");

        var txtFile = Substitute.For<IWorkItemFile>();
        txtFile.Name.Returns("output.txt");
        txtFile.Link.Returns("https://helix.dot.net/files/output.txt");

        _mockApi.ListWorkItemFilesAsync("wi-with-trx", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { trxFile, txtFile });

        var result = await _tools.FindFiles(ValidJobId, pattern: "*.trx");

        Assert.Equal("*.trx", result.Pattern);
        Assert.Equal(50, result.ScannedItems);
        Assert.Equal(1, result.Found);

        Assert.Single(result.Results);
        Assert.Equal("wi-with-trx", result.Results[0].WorkItem);

        Assert.Single(result.Results[0].Files);
        Assert.Equal("results.trx", result.Results[0].Files[0].Name);
        Assert.Equal("https://helix.dot.net/files/results.trx", result.Results[0].Files[0].Uri);
    }

    [Fact]
    public async Task FindFilesAsync_RedactsSignedFileQueryFromReturnedUri()
    {
        const string token = "SECRET-SAS-SIGNATURE";
        const string signedUrl = "https://helix.dot.net/files/output.binlog?sv=2026-01-01&sig=" + token;
        var wi = Substitute.For<IWorkItemSummary>();
        wi.Name.Returns("wi-signed");
        _mockApi.ListWorkItemsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemSummary> { wi });
        var file = Substitute.For<IWorkItemFile>();
        file.Name.Returns("output.binlog");
        file.Link.Returns(signedUrl);
        _mockApi.ListWorkItemFilesAsync("wi-signed", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { file });

        var result = await _svc.FindFilesAsync(ValidJobId, pattern: "*.binlog");
        var entry = Assert.Single(Assert.Single(result.Results).Files);
        var serialized = JsonSerializer.Serialize(result);

        Assert.Equal("https://helix.dot.net/files/output.binlog?sv=2026-01-01&sig=REDACTED", entry.Uri);
        Assert.Contains("sig=REDACTED", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(token, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindFiles_WildcardPattern_ReturnsAllFiles()
    {
        var wi = Substitute.For<IWorkItemSummary>();
        wi.Name.Returns("wi-all");

        _mockApi.ListWorkItemsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemSummary> { wi });

        var f1 = Substitute.For<IWorkItemFile>();
        f1.Name.Returns("build.binlog");
        f1.Link.Returns("https://helix.dot.net/files/build.binlog");
        var f2 = Substitute.For<IWorkItemFile>();
        f2.Name.Returns("results.trx");
        f2.Link.Returns("https://helix.dot.net/files/results.trx");
        var f3 = Substitute.For<IWorkItemFile>();
        f3.Name.Returns("output.txt");
        f3.Link.Returns("https://helix.dot.net/files/output.txt");

        _mockApi.ListWorkItemFilesAsync("wi-all", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { f1, f2, f3 });

        var result = await _tools.FindFiles(ValidJobId, pattern: "*");

        Assert.Equal("*", result.Pattern);
        Assert.Equal(1, result.Found);
        Assert.Equal(3, result.Results[0].Files.Count);
    }

    // --- FindFiles workItem scoping tests ---

    [Fact]
    public async Task FindFiles_WithWorkItem_ScansOnlyNamedWorkItem()
    {
        var trxFile = Substitute.For<IWorkItemFile>();
        trxFile.Name.Returns("results.trx");
        trxFile.Link.Returns("https://helix.dot.net/files/results.trx");

        _mockApi.ListWorkItemFilesAsync("target-wi", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { trxFile });

        var result = await _tools.FindFiles(jobId: ValidJobId, workItem: "target-wi", pattern: "*.trx");

        Assert.Equal("*.trx", result.Pattern);
        Assert.Equal(1, result.Found);
        Assert.Single(result.Results);
        Assert.Equal("target-wi", result.Results[0].WorkItem);
        Assert.Single(result.Results[0].Files);
        Assert.Equal("results.trx", result.Results[0].Files[0].Name);

        // Single-item fast path: job-wide enumeration must not occur
        await _mockApi.DidNotReceive().ListWorkItemsAsync(ValidJobId, Arg.Any<CancellationToken>());
        await _mockApi.Received(1).ListWorkItemFilesAsync("target-wi", ValidJobId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FindFiles_WithWorkItem_DoesNotReturnOtherWorkItems()
    {
        var matchingFile = Substitute.For<IWorkItemFile>();
        matchingFile.Name.Returns("build.binlog");
        matchingFile.Link.Returns("https://helix.dot.net/files/build.binlog");

        _mockApi.ListWorkItemFilesAsync("requested-wi", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { matchingFile });

        var result = await _tools.FindFiles(jobId: ValidJobId, workItem: "requested-wi", pattern: "*.binlog");

        Assert.Equal(1, result.Found);
        Assert.All(result.Results, wi => Assert.Equal("requested-wi", wi.WorkItem));
        await _mockApi.DidNotReceive().ListWorkItemFilesAsync("other-wi", ValidJobId, Arg.Any<CancellationToken>());
    }

    // --- BatchStatus tests ---

    [Fact]
    public async Task BatchStatus_AcceptsStringArray()
    {
        // Arrange two jobs
        ArrangeJobForBatch("aaaaaaaa-1111-2222-3333-444444444444", "job-one");
        ArrangeJobForBatch("bbbbbbbb-5555-6666-7777-888888888888", "job-two");

        // BatchStatus now accepts string[] directly
        var result = await _tools.BatchStatus(new[] { "aaaaaaaa-1111-2222-3333-444444444444", "bbbbbbbb-5555-6666-7777-888888888888" });

        Assert.Equal(2, result.JobCount);
        Assert.Equal(2, result.Jobs.Count);
    }

    private void ArrangeJobForBatch(string jobId, string jobName)
    {
        var jobDetails = Substitute.For<IJobDetails>();
        jobDetails.Name.Returns(jobName);
        jobDetails.QueueId.Returns("queue1");
        jobDetails.Creator.Returns("user");
        jobDetails.Source.Returns("src");
        jobDetails.Created.Returns("2025-07-18T10:00:00Z");
        jobDetails.Finished.Returns("2025-07-18T10:30:00Z");

        _mockApi.GetJobDetailsAsync(jobId, Arg.Any<CancellationToken>())
            .Returns(jobDetails);

        var wi = Substitute.For<IWorkItemSummary>();
        wi.Name.Returns("wi1");

        _mockApi.ListWorkItemsAsync(jobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemSummary> { wi });

        var detail = Substitute.For<IWorkItemDetails>();
        detail.ExitCode.Returns(0);
        detail.State.Returns("Finished");
        detail.MachineName.Returns("machine1");
        detail.Started.Returns(new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero));
        detail.Finished.Returns(new DateTimeOffset(2025, 7, 18, 10, 1, 0, TimeSpan.Zero));

        _mockApi.GetWorkItemDetailsAsync("wi1", jobId, Arg.Any<CancellationToken>())
            .Returns(detail);
    }

    // --- Helpers ---

    private void ArrangeJobWithWorkItems()
    {
        var jobDetails = Substitute.For<IJobDetails>();
        jobDetails.Name.Returns("test-job");
        jobDetails.QueueId.Returns("windows.10.amd64");
        jobDetails.Creator.Returns("testuser@microsoft.com");
        jobDetails.Source.Returns("pr/12345");
        jobDetails.Created.Returns("2025-07-18T10:00:00Z");
        jobDetails.Finished.Returns("2025-07-18T10:30:00Z");

        _mockApi.GetJobDetailsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(jobDetails);

        var wi1 = Substitute.For<IWorkItemSummary>();
        wi1.Name.Returns("workitem-ok");
        var wi2 = Substitute.For<IWorkItemSummary>();
        wi2.Name.Returns("workitem-bad");

        _mockApi.ListWorkItemsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemSummary> { wi1, wi2 });

        var detail1 = Substitute.For<IWorkItemDetails>();
        detail1.ExitCode.Returns(0);
        detail1.State.Returns("Finished");
        detail1.MachineName.Returns("helix-win-01");
        detail1.Started.Returns(new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero));
        detail1.Finished.Returns(new DateTimeOffset(2025, 7, 18, 10, 2, 34, TimeSpan.Zero));

        var detail2 = Substitute.For<IWorkItemDetails>();
        detail2.ExitCode.Returns(1);
        detail2.State.Returns("Finished");
        detail2.MachineName.Returns("helix-linux-03");
        detail2.Started.Returns(new DateTimeOffset(2025, 7, 18, 10, 0, 0, TimeSpan.Zero));
        detail2.Finished.Returns(new DateTimeOffset(2025, 7, 18, 10, 0, 45, TimeSpan.Zero));

        _mockApi.GetWorkItemDetailsAsync("workitem-ok", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(detail1);
        _mockApi.GetWorkItemDetailsAsync("workitem-bad", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(detail2);
    }

    private void ArrangeJobWithSingleWorkItem(int exitCode, DateTimeOffset? started, DateTimeOffset? finished)
    {
        var jobDetails = Substitute.For<IJobDetails>();
        jobDetails.Name.Returns("test-job");
        jobDetails.QueueId.Returns("queue1");
        jobDetails.Creator.Returns("user");
        jobDetails.Source.Returns("src");
        jobDetails.Created.Returns("2025-07-18T10:00:00Z");
        jobDetails.Finished.Returns("2025-07-18T10:30:00Z");

        _mockApi.GetJobDetailsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(jobDetails);

        var wi = Substitute.For<IWorkItemSummary>();
        wi.Name.Returns("wi1");

        _mockApi.ListWorkItemsAsync(ValidJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemSummary> { wi });

        var detail = Substitute.For<IWorkItemDetails>();
        detail.ExitCode.Returns(exitCode);
        detail.State.Returns("Finished");
        detail.MachineName.Returns("machine1");
        detail.Started.Returns(started);
        detail.Finished.Returns(finished);

        _mockApi.GetWorkItemDetailsAsync("wi1", ValidJobId, Arg.Any<CancellationToken>())
            .Returns(detail);
    }

    private static string GetMethodDescription<T>(string methodName)
    {
        var method = typeof(T).GetMethod(methodName);
        Assert.NotNull(method);

        var attribute = (DescriptionAttribute?)Attribute.GetCustomAttribute(method!, typeof(DescriptionAttribute));
        Assert.NotNull(attribute);
        return attribute!.Description;
    }
}
