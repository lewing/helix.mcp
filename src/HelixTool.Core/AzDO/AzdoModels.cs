using System.ComponentModel;
using System.Text.Json.Serialization;
using HelixTool.Core.Acquisition;

namespace HelixTool.Core.AzDO;

/// <summary>Generic wrapper for AzDO REST API list responses.</summary>
public sealed record AzdoListResponse<T>
{
    [JsonPropertyName("value")]
    public IReadOnlyList<T> Value { get; init; } = [];

    [JsonPropertyName("count")]
    public int Count { get; init; }
}

/// <summary>AzDO build (GET _apis/build/builds/{id}).</summary>
public sealed record AzdoBuild
{
    [JsonExtensionData]
    public IDictionary<string, System.Text.Json.JsonElement>? Properties { get; init; }

    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("buildNumber")]
    public string? BuildNumber { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("result")]
    public string? Result { get; init; }

    [JsonPropertyName("definition")]
    public AzdoBuildDefinition? Definition { get; init; }

    [JsonPropertyName("sourceBranch")]
    public string? SourceBranch { get; init; }

    [JsonPropertyName("sourceVersion")]
    public string? SourceVersion { get; init; }

    [JsonPropertyName("queueTime")]
    public DateTimeOffset? QueueTime { get; init; }

    [JsonPropertyName("startTime")]
    public DateTimeOffset? StartTime { get; init; }

    [JsonPropertyName("finishTime")]
    public DateTimeOffset? FinishTime { get; init; }

    [JsonPropertyName("requestedFor")]
    public AzdoIdentityRef? RequestedFor { get; init; }

    [JsonPropertyName("triggerInfo")]
    public AzdoTriggerInfo? TriggerInfo { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("tags")]
    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>Why the build was queued: "pullRequest", "manual", "individualCI", "batchedCI", "schedule", etc.</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    /// <summary>The team project this build belongs to (e.g. "public" or "internal").</summary>
    [JsonPropertyName("project")]
    public AzdoTeamProjectRef? Project { get; init; }

    /// <summary>The source repository for this build.</summary>
    [JsonPropertyName("repository")]
    public AzdoBuildRepository? Repository { get; init; }
}

/// <summary>Team project reference nested in a build response.</summary>
public sealed record AzdoTeamProjectRef
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

/// <summary>Build repository reference nested in a build response.</summary>
public sealed record AzdoBuildRepository
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>For GitHub-backed repos this is "owner/repo"; for AzDO Git repos it is the repo name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }
}

/// <summary>Nested build definition reference.</summary>
public sealed record AzdoBuildDefinition
{
    [JsonPropertyName("path")]
    public string? Path { get; init; }
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

/// <summary>Identity reference (requestedFor, etc.).</summary>
public sealed record AzdoIdentityRef
{
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }
}

/// <summary>
/// Trigger information for PR-triggered builds.
/// AzDO stores PR metadata in <c>pr.*</c> keys; only planning-relevant fields are modelled.
/// <c>pr.isFork</c> and <c>pr.draft</c> arrive as the strings <c>"True"</c>/<c>"False"</c>
/// and are exposed as raw strings — callers use <see cref="TryParseAzdoBool"/> to convert.
/// </summary>
public sealed record AzdoTriggerInfo
{
    /// <summary>CI commit message, e.g. "Merge pull request 42 from …". Present on PR and CI builds.</summary>
    [JsonPropertyName("ci.message")]
    public string? CiMessage { get; init; }

    [JsonPropertyName("pr.number")]
    public string? PrNumber { get; init; }

    [JsonPropertyName("pr.sourceSha")]
    public string? PrSourceSha { get; init; }

    [JsonPropertyName("pr.sourceBranch")]
    public string? PrSourceBranch { get; init; }

    /// <summary>Raw string from AzDO: <c>"True"</c> or <c>"False"</c>. Use <see cref="TryParseAzdoBool"/>.</summary>
    [JsonPropertyName("pr.isFork")]
    public string? PrIsFork { get; init; }

    /// <summary>Raw string from AzDO: <c>"True"</c> or <c>"False"</c>. Use <see cref="TryParseAzdoBool"/>.</summary>
    [JsonPropertyName("pr.draft")]
    public string? PrDraft { get; init; }

    [JsonPropertyName("pr.providerId")]
    public string? PrProviderId { get; init; }

    /// <summary>
    /// Parse <c>"True"</c>/<c>"true"</c>/<c>"False"</c>/<c>"false"</c> to <c>bool?</c>.
    /// Returns <c>null</c> for null, empty, or unrecognised values — never throws.
    /// </summary>
    public static bool? TryParseAzdoBool(string? raw) =>
        raw is null ? null :
        raw.Equals("true", StringComparison.OrdinalIgnoreCase) ? true :
        raw.Equals("false", StringComparison.OrdinalIgnoreCase) ? false :
        null;
}

/// <summary>Query parameters for filtering builds (client-side, not serialized from API).</summary>
public sealed record AzdoBuildFilter
{
    public string? DefinitionName { get; init; }
    public IReadOnlyList<int>? DefinitionIds { get; init; }
    public string? BuildNumber { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public string? Result { get; init; }
    public string? Reason { get; init; }
    public string? RepositoryId { get; init; }
    public string? RepositoryType { get; init; }
    public string? PrNumber { get; init; }
    public string? Branch { get; init; }
    public int? DefinitionId { get; init; }
    public int? Top { get; init; }
    [JsonPropertyName("status")]
    public string? StatusFilter { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StatusApplied { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TimeField { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompatibilityStrategy { get; init; }
    public DateTimeOffset? MinTime { get; init; }
    public DateTimeOffset? MaxTime { get; init; }
    public string? QueryOrder { get; init; }
}

/// <summary>
/// Server-side defaults for <see cref="AzdoBuildFilter"/> optional fields.
/// Null (or omitted) in the filter means "use server default"; these constants name those defaults
/// so that both the HTTP client and cache layer can reference the same canonical strings.
/// </summary>
public static class AzdoBuildFilterDefaults
{
    /// <summary>AzDO REST default for <c>queryOrder</c>: newest-queued builds first.</summary>
    public const string QueryOrder = "queueTimeDescending";

    /// <summary>AzDO REST default for <c>outcomes</c> on test results: failed tests only.</summary>
    public const string Outcomes = "Failed";
}

/// <summary>Build timeline (GET _apis/build/builds/{id}/timeline).</summary>
public sealed record AzdoTimeline
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("records")]
    public IReadOnlyList<AzdoTimelineRecord> Records { get; init; } = [];
}

/// <summary>Single timeline record (Stage, Phase, Job, or Task).</summary>
public sealed record AzdoTimelineRecord
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("parentId")]
    public string? ParentId { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }

    [JsonPropertyName("result")]
    public string? Result { get; init; }

    [JsonPropertyName("startTime")]
    public DateTimeOffset? StartTime { get; init; }

    [JsonPropertyName("finishTime")]
    public DateTimeOffset? FinishTime { get; init; }

    [JsonPropertyName("log")]
    public AzdoLogReference? Log { get; init; }

    [JsonPropertyName("order")]
    public int? Order { get; init; }

    [JsonPropertyName("issues")]
    public IReadOnlyList<AzdoIssue>? Issues { get; init; }

    [JsonPropertyName("workerName")]
    public string? WorkerName { get; init; }

    [JsonPropertyName("attempt")]
    public int? Attempt { get; init; }

    [JsonPropertyName("previousAttempts")]
    public IReadOnlyList<AzdoTimelineAttempt>? PreviousAttempts { get; init; }
}

/// <summary>Log reference within a timeline record.</summary>
public sealed record AzdoLogReference
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }
}

/// <summary>Previous attempt reference for retried timeline records.</summary>
public sealed record AzdoTimelineAttempt
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("timelineId")]
    public string? TimelineId { get; init; }

    [JsonPropertyName("attempt")]
    public int Attempt { get; init; }
}

/// <summary>Issue (error/warning) attached to a timeline record.</summary>
public sealed record AzdoIssue
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("category")]
    public string? Category { get; init; }
}

/// <summary>Commit/change associated with a build.</summary>
public sealed record AzdoBuildChange
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("author")]
    public AzdoChangeAuthor? Author { get; init; }

    [JsonPropertyName("timestamp")]
    public DateTimeOffset? Timestamp { get; init; }
}

/// <summary>Author of a build change.</summary>
public sealed record AzdoChangeAuthor
{
    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }
}

/// <summary>AzDO test run (GET _apis/test/runs).</summary>
public sealed record AzdoTestRun
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }

    [JsonPropertyName("totalTests")]
    public int TotalTests { get; init; }

    [JsonPropertyName("passedTests")]
    public int PassedTests { get; init; }

    [JsonPropertyName("unanalyzedTests")]
    public int UnanalyzedTests { get; init; }

    [JsonPropertyName("failedTests")]
    public int FailedTests
    {
        get => _failedTests ?? UnanalyzedTests;
        init => _failedTests = value;
    }

    [JsonPropertyName("incompleteTests")]
    public int IncompleteTests { get; init; }

    [JsonPropertyName("notApplicableTests")]
    public int NotApplicableTests { get; init; }

    [JsonPropertyName("startedDate")]
    public DateTimeOffset? StartedDate { get; init; }

    [JsonPropertyName("completedDate")]
    public DateTimeOffset? CompletedDate { get; init; }

    [JsonPropertyName("buildConfiguration")]
    public AzdoBuildConfiguration? BuildConfiguration { get; init; }

    private readonly int? _failedTests;
}

/// <summary>Build configuration reference on a test run.</summary>
public sealed record AzdoBuildConfiguration
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("buildDefinitionId")]
    public int? BuildDefinitionId { get; init; }
}

/// <summary>Formatted build summary returned by <see cref="AzdoService.GetBuildSummaryAsync"/>.</summary>
public sealed record AzdoBuildSummary(
    int Id,
    string? BuildNumber,
    string? Status,
    string? Result,
    string? DefinitionName,
    int? DefinitionId,
    string? SourceBranch,
    string? SourceVersion,
    DateTimeOffset? QueueTime,
    DateTimeOffset? StartTime,
    DateTimeOffset? FinishTime,
    TimeSpan? Duration,
    string? RequestedFor,
    string WebUrl);

/// <summary>Build artifact (GET _apis/build/builds/{id}/artifacts).</summary>
public sealed record AzdoBuildArtifact
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>GUID of the Job timeline record that published this artifact.</summary>
    [JsonPropertyName("source")]
    public string? Source { get; init; }

    [JsonPropertyName("resource")]
    public AzdoArtifactResource? Resource { get; init; }
}

/// <summary>Resource details for a build artifact.</summary>
public sealed record AzdoArtifactResource
{
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("data")]
    public string? Data { get; init; }

    [JsonPropertyName("downloadUrl")]
    public string? DownloadUrl { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>Bag of artifact metadata; <c>artifactsize</c> is present for Pipeline artifacts.</summary>
    [JsonPropertyName("properties")]
    public IReadOnlyDictionary<string, string>? Properties { get; init; }
}

/// <summary>Attachment on a test result (GET _apis/test/Runs/{runId}/Results/{resultId}/attachments).</summary>
public sealed record AzdoTestAttachment
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("fileName")]
    public string? FileName { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("comment")]
    public string? Comment { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("createdDate")]
    public DateTimeOffset? CreatedDate { get; init; }
}

/// <summary>Individual test result within a test run.</summary>
public sealed record AzdoTestResult
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("testCaseTitle")]
    public string? TestCaseTitle { get; init; }

    [JsonPropertyName("outcome")]
    public string? Outcome { get; init; }

    [JsonPropertyName("durationInMs")]
    public double? DurationInMs { get; init; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; init; }

    [JsonPropertyName("stackTrace")]
    public string? StackTrace { get; init; }

    [JsonPropertyName("automatedTestName")]
    public string? AutomatedTestName { get; init; }
}

/// <summary>A Helix job extracted from a build timeline's "Send to Helix" task records.</summary>
public sealed record HelixJobFromBuild(
    string HelixJobId,
    string ParentJobName,
    string Result,
    List<string> FailedWorkItems)
{
    /// <summary>Path-independent execution state: running, pending, or completed.</summary>
    [JsonPropertyName("state")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; init; }

    /// <summary>Helix queue identifier when supplied by the Helix-side projection.</summary>
    [JsonPropertyName("queueId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? QueueId { get; init; }

    /// <summary>Initial work-item count reported by Helix.</summary>
    [JsonPropertyName("workItemCount")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WorkItemCount { get; init; }

    /// <summary>Whether another returned Helix job identifies this job as its predecessor.</summary>
    [JsonPropertyName("superseded")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Superseded { get; init; }

    /// <summary>Number of error issues on the AzDO task that produced this row.</summary>
    [JsonPropertyName("taskErrorCount")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TaskErrorCount { get; init; }

    /// <summary>Number of warning issues on the AzDO task that produced this row.</summary>
    [JsonPropertyName("taskWarningCount")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TaskWarningCount { get; init; }

    /// <summary>Bounded AzDO issue evidence for an issue-only row with no Helix job ID.</summary>
    [JsonPropertyName("messages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Messages { get; init; }
}

/// <summary>Issue evidence from an AzDO timeline task record.</summary>
public sealed record HelixTimelineIssue(
    [property: JsonPropertyName("recordId")] string RecordId,
    [property: JsonPropertyName("taskName")] string TaskName,
    [property: JsonPropertyName("parentJobName")] string ParentJobName,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("result")] string Result,
    [property: JsonPropertyName("errorCount")] int ErrorCount,
    [property: JsonPropertyName("warningCount")] int WarningCount,
    [property: JsonPropertyName("messages")] List<string> Messages);

/// <summary>Result of extracting Helix jobs from a build timeline.</summary>
public sealed record HelixJobsFromBuildResult(
    string BuildId,
    int TotalHelixJobs,
    int FailedHelixJobs,
    List<HelixJobFromBuild> Jobs)
{
    [JsonPropertyName("truncated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Truncated { get; init; }
    
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }

    /// <summary>Computed Helix source string used by the primary lookup.</summary>
    [JsonPropertyName("source")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; init; }

    /// <summary>Discovery path used for this result: helix or timeline.</summary>
    [JsonPropertyName("strategy")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Strategy { get; init; }

    /// <summary>Jobs whose pass/fail outcome is unavailable from the selected discovery source.</summary>
    [JsonPropertyName("outcomeUnknownHelixJobs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int OutcomeUnknownHelixJobs { get; init; }

    /// <summary>
    /// Issue-bearing AzDO task records. Null means timeline evidence was unavailable;
    /// an empty list means the timeline was fetched and contained no issue-bearing tasks.
    /// </summary>
    [JsonPropertyName("timelineIssues")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<HelixTimelineIssue>? TimelineIssues { get; init; }

    /// <summary>False when fallback output was produced but provider acquisition evidence is incomplete.</summary>
    [JsonPropertyName("complete")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Complete { get; init; }

    /// <summary>Helix-side primary lookup acquisition failure preserved when timeline fallback is used.</summary>
    [JsonPropertyName("primaryAcquisitionError")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AcquisitionError? PrimaryAcquisitionError { get; init; }

    /// <summary>AzDO timeline acquisition failure preserved when failure evidence is unavailable.</summary>
    [JsonPropertyName("timelineAcquisitionError")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AcquisitionError? TimelineAcquisitionError { get; init; }
}

/// <summary>A single timeline record matching a search pattern.</summary>
public sealed class TimelineSearchMatch
{
    [JsonPropertyName("recordId")] public string RecordId { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("type")] public string Type { get; init; } = "";
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("result")] public string? Result { get; init; }
    [JsonPropertyName("duration")] public string? Duration { get; init; }
    [JsonPropertyName("logId")] public int? LogId { get; init; }
    [JsonPropertyName("matchedIssues")] public List<string> MatchedIssues { get; init; } = [];
    [JsonPropertyName("parentName")] public string? ParentName { get; init; }

    /// <summary>Raw timeline record for programmatic access (excluded from JSON serialization).</summary>
    [JsonIgnore] public AzdoTimelineRecord? Record { get; init; }
}

/// <summary>Result of searching timeline records by pattern.</summary>
public sealed class TimelineSearchResult
{
    [JsonPropertyName("build")] public string Build { get; init; } = "";
    [JsonPropertyName("pattern")] public string Pattern { get; init; } = "";
    [JsonPropertyName("totalRecords")] public int TotalRecords { get; init; }
    [JsonPropertyName("matchCount")] public int MatchCount { get; init; }
    [JsonPropertyName("matches")] public List<TimelineSearchMatch> Matches { get; init; } = [];
    [JsonPropertyName("truncated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Truncated { get; init; }
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }
}

/// <summary>A log entry from the AzDO Build Logs List API (GET _apis/build/builds/{id}/logs).</summary>
public sealed record AzdoBuildLogEntry
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("lineCount")]
    public long LineCount { get; init; }

    [JsonPropertyName("createdOn")]
    public DateTimeOffset? CreatedOn { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("url")]
    public string? Url { get; init; }
}

/// <summary>Matches found in a single log step during a cross-step search.</summary>
public sealed class StepSearchResult
{
    [JsonPropertyName("logId")] public int LogId { get; init; }
    [JsonPropertyName("stepName")] public string StepName { get; init; } = "";
    [JsonPropertyName("stepType")] public string? StepType { get; init; }
    [JsonPropertyName("stepResult")] public string? StepResult { get; init; }
    [JsonPropertyName("parentName")] public string? ParentName { get; init; }
    [JsonPropertyName("lineCount")] public long LineCount { get; init; }
    [JsonPropertyName("matchCount")] public int MatchCount { get; init; }
    [JsonPropertyName("matches")] public List<LogMatch> Matches { get; init; } = [];
}

/// <summary>Result of searching across all log steps in a build.</summary>
public sealed class CrossStepSearchResult
{
    [JsonPropertyName("build")] public string Build { get; init; } = "";
    [JsonPropertyName("pattern")] public string Pattern { get; init; } = "";
    [JsonPropertyName("totalLogsInBuild")] public int TotalLogsInBuild { get; init; }
    [JsonPropertyName("logsSearched")] public int LogsSearched { get; init; }
    [JsonPropertyName("logsSkipped")] public int LogsSkipped { get; init; }
    [JsonPropertyName("totalMatchCount")] public int TotalMatchCount { get; init; }
    [JsonPropertyName("stoppedEarly")] public bool StoppedEarly { get; init; }
    [JsonPropertyName("steps")] public List<StepSearchResult> Steps { get; init; } = [];
}

/// <summary>GitHub issue URL evidence extracted from AzDO build tags and timeline issues, not Build Insights match results.</summary>
public sealed record BuildAnalysisResult
{
    [JsonPropertyName("buildId")] public string BuildId { get; init; } = "";
    [JsonPropertyName("buildResult")] public string? BuildResult { get; init; }
    [JsonPropertyName("knownIssues")]
    [Description("GitHub issue URLs found in build tags or timeline issue messages; not Build Insights matched KBEs. Build Insights does not record its matches here, so an empty list does not mean Build Insights found no matches.")]
    public List<KnownIssueMatch> KnownIssues { get; init; } = [];
    [JsonPropertyName("unmatchedFailures")]
    [Description("Error messages without a GitHub issue URL on non-succeeded timeline records; not failures classified as unmatched by Build Insights.")]
    public List<string> UnmatchedFailures { get; init; } = [];
    [JsonPropertyName("analysisSource")]
    [Description("AzDO evidence sources containing GitHub issue URLs (build tags and/or timeline issues); null means no such URLs were found, not that Build Insights found no matches.")]
    public string? AnalysisSource { get; init; }
    [JsonPropertyName("truncated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Truncated { get; init; }
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; init; }
}

/// <summary>A GitHub issue URL found in an AzDO build tag or timeline issue message; not a confirmed Build Insights match.</summary>
public sealed record KnownIssueMatch
{
    [JsonPropertyName("issueNumber")] public int IssueNumber { get; init; }
    [JsonPropertyName("repository")] public string Repository { get; init; } = "";
    [JsonPropertyName("issueUrl")] public string IssueUrl { get; init; } = "";
    [JsonPropertyName("issueTitle")] public string? IssueTitle { get; init; }
    [JsonPropertyName("matchedFailures")]
    [Description("Timeline record names (or issue messages when unnamed) associated with messages containing this GitHub issue URL; not verified Build Insights failure matches.")]
    public List<string> MatchedFailures { get; init; } = [];
}
