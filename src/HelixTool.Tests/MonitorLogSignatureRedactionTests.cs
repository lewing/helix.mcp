using System.Text;
using System.Text.Json;
using HelixTool.Core;
using HelixTool.Core.AzDO;
using HelixTool.Core.Cache;
using HelixTool.Core.Delivery;
using HelixTool.Core.Helix;
using HelixTool.Mcp.Tools;
using NSubstitute;
using Xunit;

namespace HelixTool.Tests;

// The arcade "Monitor Helix Jobs" step writes signed console URLs into AzDO task logs and timeline
// issues. Text hlx returns must replace only the SAS sig value; cached, downloaded, and snapshot
// bytes must stay verbatim. All signature material below is obviously fake.
[Collection("AzdoTokenEnv")]
public sealed class MonitorLogSignatureRedactionTests : IDisposable
{
    private const string Org = "dnceng-public";
    private const string Project = "public";
    private const int BuildId = 42;
    private const int LogId = 7;
    private const string HelixJobId = "0b9a1c2d-3e4f-4a5b-8c6d-7e8f9a0b1c2d";
    private const string ConsoleRecoveredHelixJobId = "5c6d7e8f-9a0b-4c1d-8e2f-3a4b5c6d7e8f";
    private const string WorkItem = "System.Foo.Tests";
    private const string MonitorJobRecordId = "11111111-2222-4333-8444-555555555555";
    private const string MonitorTaskRecordId = "66666666-7777-4888-9999-aaaaaaaaaaaa";
    private const string UnnamedTaskRecordId = "bbbbbbbb-cccc-4ddd-8eee-ffffffffffff";
    private const string GitHubIssueUrl = "https://github.com/dotnet/runtime/issues/12345";

    private const string FakeSigCore = "FAKEsignatureValue0123456789abcdefABCDEF";
    private const string FakeSig = FakeSigCore + "%2B%2F%3D";
    private const string ConsoleUrlPrefix =
        "https://helixr1107v0xdeko0k025g8.blob.core.windows.net/dotnet-runtime-refs-heads-main-0b9a1c2d3e4f4a5b8c6d/System.Foo.Tests/1/console.abcd1234.log?helixlogtype=result&sv=2023-11-03&se=2026-12-09T00%3A00%3A00Z&sr=c&sp=rl&sig=";
    private const string SignedConsoleUrl = ConsoleUrlPrefix + FakeSig;
    private const string RedactedConsoleUrl = ConsoleUrlPrefix + "REDACTED";
    private const string NonSecretUrl =
        "https://dev.azure.com/dnceng/internal/_build/results?buildId=123&view=ms.vss-test-web.build-test-results-tab";
    private const string MonitorWarning =
        "Work item 'System.Foo.Tests' in job 'Some Leg - Windows.11.Amd64 (" + HelixJobId + ")' failed (Finished, exit code 1).";
    private const string MonitorSummary =
        "Failed work item information:\n" +
        "├─ System.Foo.Tests (Job: Some Leg - Windows.11.Amd64 (" + HelixJobId + ")) (Finished, exit code 1)\n" +
        "│  └─ Console: " + SignedConsoleUrl;

    private static readonly string[] MonitorLogLines =
    [
        "##[section]Starting: Monitor Helix Jobs",
        "Waiting for Helix jobs to finish...",
        "##[warning]" + MonitorWarning,
        "Console: " + SignedConsoleUrl,
        "Test results: " + NonSecretUrl,
        "##[section]Finishing: Monitor Helix Jobs",
    ];
    private static readonly string MonitorLog = string.Join('\n', MonitorLogLines);
    private static readonly string[] ExpectedConsoleContext =
    [
        "##[warning]" + MonitorWarning,
        "Console: " + RedactedConsoleUrl,
        "Test results: " + NonSecretUrl,
    ];

    private readonly string _root = Path.GetFullPath(Path.Combine(".test-runtime", $"monitor-sig-{Guid.NewGuid():N}"));
    private readonly List<string> _downloadedPaths = [];
    private readonly IAzdoApiClient _azdo = Substitute.For<IAzdoApiClient>();
    private readonly IHelixApiClient _helix = Substitute.For<IHelixApiClient>();

    public void Dispose()
    {
        foreach (var path in _downloadedPaths)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                else if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        CacheTestCleanup.DeleteRoot(_root);
    }

    // ── Encodings and boundaries (exercised through azdo_log's service path) ──

    [Theory]
    [InlineData(
        "https://acct.blob.core.windows.net/c/console.log?sig=" + FakeSig + "&sv=2023-11-03&sp=rl",
        "https://acct.blob.core.windows.net/c/console.log?sig=REDACTED&sv=2023-11-03&sp=rl")]
    [InlineData(
        "Console: https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=" + FakeSig + " (Finished, exit code 1)",
        "Console: https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=REDACTED (Finished, exit code 1)")]
    [InlineData(
        "<a href=\"https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&amp;sig=" + FakeSig + "&amp;sp=rl\">console</a>",
        "<a href=\"https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&amp;sig=REDACTED&amp;sp=rl\">console</a>")]
    [InlineData(
        "{\"console\":\"https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03\\u0026sig=" + FakeSig + "\\u0026sp=rl\",\"exitCode\":1}",
        "{\"console\":\"https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03\\u0026sig=REDACTED\\u0026sp=rl\",\"exitCode\":1}")]
    [InlineData(
        "redirect=https%3A%2F%2Facct.blob.core.windows.net%2Fc%2Fa.log%3Fsv%3D2023-11-03%26sig%3D" + FakeSigCore + "%252B%252F%253D next",
        "redirect=https%3A%2F%2Facct.blob.core.windows.net%2Fc%2Fa.log%3Fsv%3D2023-11-03%26sig%3DREDACTED next")]
    [InlineData(
        "redirect=https%3A%2F%2Facct.blob.core.windows.net%2Fc%2Fa.log%3Fsv%3D2023-11-03%26sig%3D" + FakeSigCore + "%252B%26sp%3Drl next",
        "redirect=https%3A%2F%2Facct.blob.core.windows.net%2Fc%2Fa.log%3Fsv%3D2023-11-03%26sig%3DREDACTED%26sp%3Drl next")]
    [InlineData(
        "https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&SIG=" + FakeSig + "&sp=rl",
        "https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&SIG=REDACTED&sp=rl")]
    [InlineData(
        "[console](https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=" + FakeSig + ") done",
        "[console](https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=REDACTED) done")]
    [InlineData(
        "url='https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=" + FakeSig + "' done",
        "url='https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=REDACTED' done")]
    [InlineData(
        "https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=REDACTED&sp=rl",
        "https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=REDACTED&sp=rl")]
    [InlineData(NonSecretUrl, NonSecretUrl)]
    [InlineData(
        "https://example.com/page?signal=keep&design=keep&assig=keep&sigma=keep",
        "https://example.com/page?signal=keep&design=keep&assig=keep&sigma=keep")]
    public async Task AzdoLog_RedactsOnlySignatureValueAcrossEncodings(string raw, string expected)
    {
        SetupAzdoLog(raw);

        var output = await new AzdoService(_azdo).GetBuildLogAsync(BuildId.ToString(), LogId);

        Assert.NotNull(output);
        Assert.DoesNotContain(FakeSigCore, output, StringComparison.Ordinal);
        Assert.Equal(expected, output, ignoreCase: true);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task AzdoLog_SignatureRedactionNeverCrossesLineBreak(string newline)
    {
        var raw = string.Join(newline,
            "https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=" + FakeSig,
            "ABCDEF0123456789 next line",
            "https://acct.blob.core.windows.net/c/b.log?sv=2023-11-03&sig=",
            "ABCDEF0123456789 after empty value");
        SetupAzdoLog(raw);

        var output = await new AzdoService(_azdo).GetBuildLogAsync(BuildId.ToString(), LogId);

        Assert.NotNull(output);
        Assert.DoesNotContain(FakeSigCore, output, StringComparison.Ordinal);
        var lines = output.Split(newline);
        Assert.Equal(4, lines.Length);
        Assert.Equal("https://acct.blob.core.windows.net/c/a.log?sv=2023-11-03&sig=REDACTED", lines[0], ignoreCase: true);
        Assert.Equal("ABCDEF0123456789 next line", lines[1]);
        Assert.StartsWith("https://acct.blob.core.windows.net/c/b.log?sv=2023-11-03&sig=", lines[2], StringComparison.Ordinal);
        Assert.Equal("ABCDEF0123456789 after empty value", lines[3]);
    }

    // ── AzDO surfaces ──

    [Theory]
    [InlineData(null, 6)]
    [InlineData(3, 6)]
    [InlineData(3, 1000)]
    public async Task AzdoLogTool_RedactsMonitorConsoleSignature(int? tailLines, int lineCount)
    {
        SetupAzdoLog(MonitorLog);
        _azdo.GetBuildLogsListAsync(Org, Project, BuildId, Arg.Any<CancellationToken>())
            .Returns(new List<AzdoBuildLogEntry> { new() { Id = LogId, LineCount = lineCount } });

        var output = await AzdoTools().Log(BuildId.ToString(), LogId, tailLines);

        Assert.DoesNotContain(FakeSigCore, output, StringComparison.Ordinal);
        Assert.Contains("Console: " + RedactedConsoleUrl, output, StringComparison.Ordinal);
        Assert.Contains("Test results: " + NonSecretUrl, output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AzdoSearchLogTool_RedactsBeforeMatchingAndKeepsLineNumbers(bool withLogId)
    {
        SetupAzdoLog(MonitorLog);
        SetupAzdoTimeline(MonitorJob(), MonitorTask(MonitorIssues()));
        _azdo.GetBuildLogsListAsync(Org, Project, BuildId, Arg.Any<CancellationToken>())
            .Returns(new List<AzdoBuildLogEntry> { new() { Id = LogId, LineCount = MonitorLogLines.Length } });
        var tools = AzdoTools();
        int? logId = withLogId ? LogId : null;

        var bySignature = await tools.SearchLog(BuildId.ToString(), logId, pattern: FakeSigCore[..16], contextLines: 0);
        Assert.Equal(0, bySignature.TotalMatchCount);
        Assert.Empty(bySignature.Steps.SelectMany(step => step.Matches));

        var byConsole = await tools.SearchLog(BuildId.ToString(), logId, pattern: "Console:", contextLines: 1);
        var step = Assert.Single(byConsole.Steps);
        var match = Assert.Single(step.Matches);
        Assert.Equal(4, match.LineNumber);
        Assert.Equal("Console: " + RedactedConsoleUrl, match.Line);
        Assert.Equal(ExpectedConsoleContext, match.Context);
        Assert.Equal(MonitorLogLines.Length, step.LineCount);
    }

    [Fact]
    public async Task AzdoSearchTimeline_RedactsIssueMessagesBeforeMatching()
    {
        SetupAzdoTimeline(MonitorJob(), MonitorTask(MonitorIssues()));
        var service = new AzdoService(_azdo);

        var bySignature = await service.SearchTimelineAsync(BuildId.ToString(), FakeSigCore[..16], resultFilter: "all");
        Assert.Equal(0, bySignature.MatchCount);
        Assert.Empty(bySignature.Matches);

        var byConsole = await service.SearchTimelineAsync(BuildId.ToString(), "Console:", resultFilter: "all");
        var match = Assert.Single(byConsole.Matches);
        Assert.Equal(MonitorTaskRecordId, match.RecordId);
        Assert.Equal(
            [MonitorWarning + "\nConsole: " + RedactedConsoleUrl, Redacted(MonitorSummary)],
            match.MatchedIssues);
        Assert.DoesNotContain(FakeSigCore, JsonSerializer.Serialize(byConsole), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AzdoTimelineTool_TriagePreviewsAndFullRecordsRedactIssueSignatures()
    {
        SetupAzdoTimeline(MonitorJob(), MonitorTask(MonitorIssues()));
        var tools = AzdoTools();

        var triage = await tools.Timeline(
            BuildId.ToString(), filter: "all", expand: "none", previewChars: 4000, previewIssueLimit: 10, limit: 100);
        var previews = triage.TriageRows!.SelectMany(row => row.IssuePreviews).Select(preview => preview.Message).ToList();
        Assert.Contains(MonitorWarning + "\nConsole: " + RedactedConsoleUrl, previews);
        Assert.Contains(Redacted(MonitorSummary), previews);
        Assert.Contains("Test results: " + NonSecretUrl, previews);
        Assert.DoesNotContain(FakeSigCore, JsonSerializer.Serialize(triage), StringComparison.Ordinal);

        var full = await tools.Timeline(
            BuildId.ToString(), recordId: MonitorTaskRecordId, projection: "full", expand: "none");
        var record = Assert.Single(full.FullRecords!);
        var messages = record.Issues!.Select(issue => issue.Message).ToList();
        Assert.Contains(MonitorWarning + "\nConsole: " + RedactedConsoleUrl, messages);
        Assert.Contains(Redacted(MonitorSummary), messages);
        Assert.Contains("Test results: " + NonSecretUrl, messages);
        Assert.DoesNotContain(FakeSigCore, JsonSerializer.Serialize(full), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AzdoTimelineTool_PreviewClippedInsideSignatureDoesNotLeakSignaturePrefix()
    {
        SetupAzdoTimeline(MonitorJob(), MonitorTask(MonitorIssues()));
        var message = MonitorWarning + "\nConsole: " + SignedConsoleUrl;
        var clipInsideSignature = message.IndexOf(FakeSigCore, StringComparison.Ordinal) + 12;

        var triage = await AzdoTools().Timeline(
            BuildId.ToString(), filter: "all", expand: "none", previewChars: clipInsideSignature, previewIssueLimit: 10, limit: 100);

        Assert.DoesNotContain(FakeSigCore[..8], JsonSerializer.Serialize(triage), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AzdoBuildAnalysis_RedactsUnmatchedFailuresAndMatchedFailureFallbackText()
    {
        var knownIssueMessage = "Known issue " + GitHubIssueUrl + " matched this failure.\nConsole: " + SignedConsoleUrl;
        SetupAzdoBuild();
        SetupAzdoTimeline(
            MonitorJob(),
            MonitorTask(MonitorIssues()),
            new AzdoTimelineRecord
            {
                Id = UnnamedTaskRecordId,
                ParentId = MonitorJobRecordId,
                Type = "Task",
                Name = null,
                State = "completed",
                Result = "failed",
                Issues = [new() { Type = "error", Category = "General", Message = knownIssueMessage }]
            });

        var result = await new AzdoService(_azdo).GetBuildAnalysisAsync(BuildId.ToString());

        Assert.Contains("[Monitor Helix Jobs] " + Redacted(MonitorSummary), result.UnmatchedFailures);
        var knownIssue = Assert.Single(result.KnownIssues);
        Assert.Equal(GitHubIssueUrl, knownIssue.IssueUrl);
        Assert.Equal(Redacted(knownIssueMessage), Assert.Single(knownIssue.MatchedFailures));
        Assert.DoesNotContain(FakeSigCore, JsonSerializer.Serialize(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AzdoEvidencePlan_ParsesRawMonitorTextButEmitsRedactedDetails()
    {
        SetupAzdoBuild();
        SetupAzdoTimeline(
            MonitorJob(),
            MonitorTask(
            [
                new() { Type = "warning", Category = "General", Message = MonitorWarning + "\nConsole: " + SignedConsoleUrl },
                new()
                {
                    Type = "warning",
                    Category = "General",
                    Message = "Work item 'System.Bar.Tests' in job 'Some Leg - Windows.11.Amd64 (" + HelixJobId +
                        ")' failed (Finished, exit code 2, console " + SignedConsoleUrl + ")."
                },
                new()
                {
                    Type = "warning",
                    Category = "General",
                    Message = "Work item 'System.Baz.Tests' in job 'Other Leg - Ubuntu.2204.Amd64' failed (Finished, exit code 3).\n" +
                        "Console: https://helix.dot.net/api/2019-06-17/jobs/" + ConsoleRecoveredHelixJobId +
                        "/workitems/System.Baz.Tests/console?sv=2023-11-03&sp=r&sig=" + FakeSig
                },
                new() { Type = "error", Category = "General", Message = MonitorSummary },
            ]));
        _azdo.GetBuildArtifactsAsync(Org, Project, BuildId, Arg.Any<CancellationToken>())
            .Returns(Array.Empty<AzdoBuildArtifact>());

        var plan = await new AzdoService(_azdo).GetEvidencePlanAsync(BuildId.ToString(), new AzdoEvidencePlanOptions
        {
            JobResults = ["failed", "canceled"],
            ArtifactPattern = "*",
            Match = "auto"
        });

        Assert.Equal(3, plan.HelixFailures.Count);
        var foo = Assert.Single(plan.HelixFailures, failure => failure.WorkItem == "System.Foo.Tests");
        Assert.Equal(HelixJobId, foo.HelixJobId);
        Assert.Equal("Some Leg", foo.Leg);
        Assert.Equal("Windows.11.Amd64", foo.Queue);
        Assert.Equal("Finished", foo.State);
        Assert.Equal(1, foo.ExitCode);
        var bar = Assert.Single(plan.HelixFailures, failure => failure.WorkItem == "System.Bar.Tests");
        Assert.Equal(HelixJobId, bar.HelixJobId);
        Assert.Equal(2, bar.ExitCode);
        Assert.Equal("Finished, exit code 2, console " + RedactedConsoleUrl, bar.Details);
        var baz = Assert.Single(plan.HelixFailures, failure => failure.WorkItem == "System.Baz.Tests");
        Assert.Equal(ConsoleRecoveredHelixJobId, baz.HelixJobId);
        Assert.Equal(3, baz.ExitCode);
        Assert.All(plan.HelixFailures, failure => Assert.Contains(failure.SuggestedFetches, fetch =>
            fetch.Tool == "helix_logs" && fetch.HelixJobId == failure.HelixJobId && fetch.WorkItem == failure.WorkItem));
        Assert.DoesNotContain(FakeSigCore, JsonSerializer.Serialize(plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AzdoHelixJobsTool_TimelineFallbackParsesRawTextButEmitsRedactedMessages()
    {
        SetupAzdoBuild();
        SetupAzdoTimeline(MonitorJob(), MonitorTask(MonitorIssues()));

        var result = await AzdoTools().HelixJobs(BuildId.ToString(), filter: "all");

        var job = Assert.Single(result.Jobs, job => job.HelixJobId == HelixJobId);
        Assert.Contains(WorkItem, job.FailedWorkItems);
        var messages = Assert.Single(result.TimelineIssues!).Messages;
        Assert.Contains(messages, message => message.Contains("Console: " + RedactedConsoleUrl, StringComparison.Ordinal));
        Assert.Contains("Test results: " + NonSecretUrl, messages);
        Assert.DoesNotContain(FakeSigCore, JsonSerializer.Serialize(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AzdoLogCache_StoresRawLogWhileServiceOutputIsRedacted()
    {
        var options = new CacheOptions { CacheRoot = Path.Combine(_root, "azdo-cache") };
        using var store = new SqliteCacheStore(options);
        SetupAzdoBuild();
        SetupAzdoLog(MonitorLog);
        var caching = new CachingAzdoApiClient(_azdo, store, options);

        var output = await new AzdoService(caching).GetBuildLogAsync(BuildId.ToString(), LogId);
        var cached = await caching.GetBuildLogAsync(Org, Project, BuildId, LogId);

        Assert.NotNull(output);
        Assert.DoesNotContain(FakeSigCore, output, StringComparison.Ordinal);
        Assert.Equal(MonitorLog, cached);
        await _azdo.Received(1).GetBuildLogAsync(
            Org, Project, BuildId, LogId, Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AzdoArtifactDownload_WritesRawBytes()
    {
        var raw = Encoding.UTF8.GetBytes(MonitorLog);
        var options = new CacheOptions { CacheRoot = Path.Combine(_root, "azdo-download"), MaxSizeBytes = 1 };
        using var cache = new SqliteCacheStore(options);
        var artifact = new AzdoBuildArtifact
        {
            Id = 7,
            Name = "drop",
            Resource = new AzdoArtifactResource { Type = "PipelineArtifact", Data = "immutable-ref" }
        };
        _azdo.GetBuildArtifactsAsync(Org, Project, BuildId, Arg.Any<CancellationToken>()).Returns(new[] { artifact });
        _azdo.OpenArtifactAsync(Org, Project, BuildId, artifact, "Logs/monitor.log", Arg.Any<CancellationToken>())
            .Returns(_ => new AzdoByteStream(new MemoryStream(raw), "text/plain", raw.Length));
        var service = new AzdoDownloadService(_azdo, cache, options, new FileEvidenceDeliveryStore(options));

        var report = await service.DownloadArtifactsAsync(
            BuildId.ToString(), new() { ArtifactName = "drop", MemberPath = "Logs/monitor.log" });

        var member = Assert.Single(Assert.Single(report.Results).Members);
        Assert.Equal(raw, await File.ReadAllBytesAsync(member.LocalPath!));
    }

    // ── Helix surfaces ──

    [Theory]
    [InlineData(null)]
    [InlineData(3)]
    public async Task HelixLogsTool_RedactsConsoleSignature(int? tail)
    {
        SetupHelixConsole(MonitorLog);

        var output = await HelixTools().Logs(HelixJobId, WorkItem, tail);

        Assert.DoesNotContain(FakeSigCore, output, StringComparison.Ordinal);
        Assert.Contains("Console: " + RedactedConsoleUrl, output, StringComparison.Ordinal);
        Assert.Contains("Test results: " + NonSecretUrl, output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("monitor.log")]
    public async Task HelixSearchTool_RedactsBeforeMatchingAndKeepsLineNumbers(string? fileName)
    {
        SetupHelixConsole(MonitorLog);
        SetupHelixFile("monitor.log", Encoding.UTF8.GetBytes(MonitorLog));
        var tools = HelixTools();
        var existingDownloadDirectories = HelixDownloadDirectories();

        var bySignature = await tools.SearchLog(HelixJobId, WorkItem, fileName, pattern: FakeSigCore[..16], contextLines: 0);
        var byConsole = await tools.SearchLog(HelixJobId, WorkItem, fileName, pattern: "Console:", contextLines: 1);
        _downloadedPaths.AddRange(HelixDownloadDirectories().Except(existingDownloadDirectories));

        Assert.Equal(0, bySignature.MatchCount);
        Assert.Empty(bySignature.Matches);
        Assert.Equal(MonitorLogLines.Length, bySignature.TotalLines);
        var match = Assert.Single(byConsole.Matches);
        Assert.Equal(4, match.LineNumber);
        Assert.Equal("Console: " + RedactedConsoleUrl, match.Line);
        Assert.Equal(ExpectedConsoleContext, match.Context);
    }

    [Fact]
    public async Task HelixConsoleCacheAndSnapshot_KeepRawBytesWhileServiceOutputIsRedacted()
    {
        var raw = Encoding.UTF8.GetBytes(MonitorLog);
        SetupHelixConsole(MonitorLog);
        var liveOptions = new CacheOptions { CacheRoot = Path.Combine(_root, "helix-cache") };
        var snapshot = Path.Combine(_root, "helix-snapshot");

        using (var store = new SqliteCacheStore(liveOptions))
        {
            await store.SetJobCompletedAsync(HelixJobId, true, TimeSpan.FromDays(1));
            var caching = new CachingHelixApiClient(_helix, store, liveOptions);

            var output = await new HelixService(caching, new HttpClient()).GetConsoleLogContentAsync(HelixJobId, WorkItem);

            Assert.DoesNotContain(FakeSigCore, output, StringComparison.Ordinal);
            Assert.Equal(raw, await ReadAllBytesAsync(await caching.GetConsoleLogAsync(WorkItem, HelixJobId)));
            await _helix.Received(1).GetConsoleLogAsync(WorkItem, HelixJobId, Arg.Any<CancellationToken>());
            await SnapshotExporter.ExportAsync(liveOptions.GetEffectiveCacheRoot(), snapshot);
        }

        var evalOptions = new CacheOptions { CacheRoot = snapshot, EvalMode = true };
        using var evalStore = new SqliteCacheStore(evalOptions);
        var replay = new CachingHelixApiClient(new OfflineHelixApiClient(), evalStore, evalOptions);
        Assert.Equal(raw, await ReadAllBytesAsync(await replay.GetConsoleLogAsync(WorkItem, HelixJobId)));
        var replayed = await new HelixService(replay, new HttpClient()).GetConsoleLogContentAsync(HelixJobId, WorkItem);
        Assert.DoesNotContain(FakeSigCore, replayed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelixDownloads_WriteRawBytes()
    {
        var raw = Encoding.UTF8.GetBytes(MonitorLog);
        SetupHelixConsole(MonitorLog);
        SetupHelixFile("monitor.log", raw);
        var service = new HelixService(_helix, new HttpClient());

        var consolePath = await service.DownloadConsoleLogAsync(HelixJobId, WorkItem);
        _downloadedPaths.Add(consolePath);
        var filePath = Assert.Single(await service.DownloadFilesAsync(HelixJobId, WorkItem, "monitor.log"));
        _downloadedPaths.Add(Path.GetDirectoryName(filePath)!);

        Assert.Equal(raw, await File.ReadAllBytesAsync(consolePath));
        Assert.Equal(raw, await File.ReadAllBytesAsync(filePath));
    }

    // ── Evidence reader ──

    [Theory]
    [InlineData("text/plain", "auto")]
    [InlineData("application/json", "utf8")]
    public async Task HlxReadEvidence_TextModeRedactsWhileBase64StaysByteForByte(string mediaType, string encoding)
    {
        var options = new CacheOptions { CacheRoot = Path.Combine(_root, "evidence") };
        var store = new FileEvidenceDeliveryStore(options);
        var isJson = mediaType == "application/json";
        var content = isJson
            ? JsonSerializer.Serialize(new { console = "Console: " + SignedConsoleUrl, results = NonSecretUrl })
            : MonitorLog;
        var raw = Encoding.UTF8.GetBytes(content);
        var descriptor = store.PutText(content, mediaType, null, null, "public");
        var reader = new HlxEvidenceMcpTools(store, options);

        var text = await reader.ReadEvidence(descriptor.EvidenceId, lengthBytes: raw.Length, encoding: encoding);
        var bytes = await reader.ReadEvidence(descriptor.EvidenceId, lengthBytes: raw.Length, encoding: "base64");

        Assert.NotNull(text.Text);
        Assert.DoesNotContain(FakeSigCore, text.Text, StringComparison.Ordinal);
        if (isJson)
        {
            using var document = JsonDocument.Parse(text.Text);
            Assert.Equal("Console: " + RedactedConsoleUrl, document.RootElement.GetProperty("console").GetString());
            Assert.Equal(NonSecretUrl, document.RootElement.GetProperty("results").GetString());
        }
        else
        {
            Assert.Equal(Redacted(MonitorLog), text.Text);
        }
        Assert.Equal(raw, Convert.FromBase64String(bytes.Data!));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(16)]
    [InlineData(61)]
    public async Task HlxReadEvidence_ChunkBoundariesInsideSignatureNeverLeakIt(int chunkBytes)
    {
        var options = new CacheOptions { CacheRoot = Path.Combine(_root, "evidence-chunks") };
        var store = new FileEvidenceDeliveryStore(options);
        var descriptor = store.PutText(MonitorLog, "text/plain", null, null, "public");
        var reader = new HlxEvidenceMcpTools(store, options);
        var chunks = new List<string>();

        for (long offset = 0; offset < descriptor.Bytes;)
        {
            var read = await reader.ReadEvidence(descriptor.EvidenceId, offset, chunkBytes, "utf8");
            Assert.True(read.ReturnedBytes > 0);
            chunks.Add(read.Text!);
            offset += read.ReturnedBytes;
        }

        Assert.All(chunks, chunk => Assert.DoesNotContain("FAKE", chunk, StringComparison.Ordinal));
        Assert.Equal(Redacted(MonitorLog), string.Concat(chunks));
    }

    // ── CI guide ──

    [Theory]
    [MemberData(nameof(GuideNames))]
    public void CiGuide_SteersMonitorConsoleUrlsAwayFromDirectDownload(string guideName)
    {
        var guide = guideName == "overview" ? CiKnowledgeService.GetOverview() : CiKnowledgeService.GetGuide(guideName);

        Assert.Contains("helix_logs", guide, StringComparison.Ordinal);
        Assert.Contains(guide.Split('\n'), line =>
            line.Contains("console", StringComparison.OrdinalIgnoreCase)
            && line.Contains("helix_download", StringComparison.Ordinal));
    }

    public static TheoryData<string> GuideNames()
    {
        var data = new TheoryData<string> { "overview", "contoso-unknown-repo" };
        foreach (var repo in CiKnowledgeService.KnownRepos.Order(StringComparer.Ordinal))
            data.Add(repo);
        return data;
    }

    // ── Helpers ──

    private static string Redacted(string text) => text.Replace(SignedConsoleUrl, RedactedConsoleUrl, StringComparison.Ordinal);

    private AzdoMcpTools AzdoTools() => new(
        new AzdoService(_azdo),
        Substitute.For<IAzdoTokenAccessor>(),
        new FileEvidenceDeliveryStore(new CacheOptions { CacheRoot = Path.Combine(_root, "delivery") }));

    private HelixMcpTools HelixTools() => new(new HelixService(_helix, new HttpClient()), Substitute.For<IHelixTokenAccessor>());

    // Uploaded-file search downloads into a per-call temp directory and deletes only the file.
    private static HashSet<string> HelixDownloadDirectories() =>
        Directory.EnumerateDirectories(Path.GetTempPath(), $"helix-{HelixJobId[..8]}-*").ToHashSet(StringComparer.Ordinal);

    private void SetupAzdoLog(string content) =>
        _azdo.GetBuildLogAsync(Org, Project, BuildId, LogId, Arg.Any<int?>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(content);

    private void SetupAzdoBuild() =>
        _azdo.GetBuildAsync(Org, Project, BuildId, Arg.Any<CancellationToken>())
            .Returns(new AzdoBuild { Id = BuildId, Status = "completed", Result = "failed" });

    private void SetupAzdoTimeline(params AzdoTimelineRecord[] records) =>
        _azdo.GetTimelineAsync(Org, Project, BuildId, Arg.Any<CancellationToken>())
            .Returns(new AzdoTimeline { Id = "timeline", Records = records });

    private void SetupHelixConsole(string content) =>
        _helix.GetConsoleLogAsync(WorkItem, HelixJobId, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(Encoding.UTF8.GetBytes(content)));

    private void SetupHelixFile(string fileName, byte[] content)
    {
        var file = Substitute.For<IWorkItemFile>();
        file.Name.Returns(fileName);
        file.Link.Returns("https://example.com/" + fileName);
        _helix.ListWorkItemFilesAsync(WorkItem, HelixJobId, Arg.Any<CancellationToken>())
            .Returns(new List<IWorkItemFile> { file });
        _helix.GetFileAsync(fileName, WorkItem, HelixJobId, Arg.Any<CancellationToken>())
            .Returns(_ => new MemoryStream(content));
    }

    private static AzdoIssue[] MonitorIssues() =>
    [
        new() { Type = "warning", Category = "General", Message = MonitorWarning + "\nConsole: " + SignedConsoleUrl },
        new() { Type = "error", Category = "General", Message = MonitorSummary },
        new() { Type = "warning", Category = "General", Message = "Test results: " + NonSecretUrl },
        new() { Type = "error", Category = "General", Message = "Bash exited with code '1'." },
    ];

    private static AzdoTimelineRecord MonitorJob() => new()
    {
        Id = MonitorJobRecordId,
        Type = "Job",
        Name = "Monitor Helix Jobs",
        State = "completed",
        Result = "failed",
        Order = 1,
        Attempt = 1
    };

    private static AzdoTimelineRecord MonitorTask(IReadOnlyList<AzdoIssue> issues) => new()
    {
        Id = MonitorTaskRecordId,
        ParentId = MonitorJobRecordId,
        Type = "Task",
        Name = "Monitor Helix Jobs",
        State = "completed",
        Result = "failed",
        Order = 4,
        Attempt = 1,
        Log = new AzdoLogReference { Id = LogId },
        Issues = issues
    };

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
    {
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            return buffer.ToArray();
        }
    }
}
