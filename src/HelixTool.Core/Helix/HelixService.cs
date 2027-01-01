using System.Xml;
using System.Xml.Linq;
using HelixTool.Core.Acquisition;
using HelixTool.Core.Cache;
using HelixTool.Core.Text;
using Microsoft.DotNet.Helix.Client;

namespace HelixTool.Core.Helix;

/// <summary>Category of work item failure.</summary>
public enum FailureCategory
{
    Unknown,
    Timeout,
    Crash,
    AssertionFailure,
    InfrastructureError,
    BuildFailure,
    TestFailure
}

/// <summary>
/// Core Helix API operations, shared between CLI and MCP server modes.
/// Requires an <see cref="IHelixApiClient"/> injected via constructor (decision D3).
/// </summary>
public class HelixService
{
    private readonly IHelixApiClient _api;
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Initializes a new instance of <see cref="HelixService"/>.
    /// </summary>
    /// <param name="api">The Helix API client to use for all SDK calls.</param>
    /// <param name="httpClient">HttpClient for direct URL downloads.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="api"/> or <paramref name="httpClient"/> is <c>null</c>.</exception>
    public HelixService(IHelixApiClient api, HttpClient httpClient)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    private static async Task<T> ClassifyHelixApiAsync<T>(
        Func<Task<T>> call,
        string operation,
        IReadOnlyDictionary<string, object?> resource,
        CancellationToken cancellationToken)
    {
        try
        {
            return await call();
        }
        catch (HttpRequestException ex)
        {
            throw HelixAcquisition.FromHttp(ex, operation, resource);
        }
        catch (RestApiException ex)
        {
            throw HelixAcquisition.FromRestApi(ex, operation, resource);
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw HelixAcquisition.Timeout(ex, operation, resource);
        }
    }

    /// <summary>Represents a single work item's name and exit code. <see cref="IsCompleted"/> is false
    /// for work items that have not finished executing (e.g. Waiting, Running, Unscheduled); for those
    /// <see cref="ExitCode"/> is the sentinel -1 and must not be interpreted as a failure.</summary>
    public record WorkItemResult(string Name, int ExitCode, string? State, string? MachineName, TimeSpan? Duration, string ConsoleLogUrl, FailureCategory? FailureCategory, bool IsCompleted = true);

    /// <summary>Aggregated pass/fail/in-progress summary for all work items in a Helix job.</summary>
    public record JobSummary(
        string JobId, string Name, string QueueId, string? QueueAlias, string Creator, string Source,
        string? Created, string? Finished,
        int TotalCount, List<WorkItemResult> Failed, List<WorkItemResult> Passed, List<WorkItemResult> InProgress,
        string? DockerTag = null);

    /// <summary>Get a pass/fail summary of all work items in a Helix job.</summary>
    /// <param name="jobId">Helix job ID (GUID) or full Helix URL.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A <see cref="JobSummary"/> with job metadata, failed items, and passed items.</returns>
    /// <exception cref="HelixException">Thrown when the job is not found or the API is unreachable.</exception>
    public async Task<JobSummary> GetJobStatusAsync(string jobId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var id = HelixIdResolver.ResolveJobId(jobId);

        var job = await ClassifyHelixApiAsync(
            () => _api.GetJobDetailsAsync(id, cancellationToken),
            "get_helix_job",
            HelixAcquisition.Resource(("jobId", id)),
            cancellationToken);
        var workItems = await ClassifyHelixApiAsync(
            () => _api.ListWorkItemsAsync(id, cancellationToken),
            "list_helix_work_items",
            HelixAcquisition.Resource(("jobId", id)),
            cancellationToken);
        if (IsMissingJobPlaceholder(job, id, workItems))
        {
            throw new HlxAcquisitionException(AcquisitionErrorFactory.Create(
                AcquisitionErrorKind.NotFound,
                "helix",
                "get_helix_job",
                HelixAcquisition.Resource(("jobId", id)),
                $"Helix job '{id}' was not found; the details endpoint returned an empty placeholder."));
        }

        var semaphore = new SemaphoreSlim(10);
        var tasks = workItems.Select(wi => wi.ExitCode == 0
            ? Task.FromResult(CreatePassedResult(wi, id))
            : CreateDetailedResultAsync(wi, id, semaphore, cancellationToken)).ToList();

        var results = await Task.WhenAll(tasks);
        // Work items whose detailed ExitCode is null are still Waiting/Running/Unscheduled
        // — they must NOT be counted as failed.
        var inProgress = results.Where(r => !r.IsCompleted).ToList();
        var failed = results.Where(r => r.IsCompleted && r.ExitCode != 0).ToList();
        var passed = results.Where(r => r.IsCompleted && r.ExitCode == 0).ToList();

        return new JobSummary(
            id,
            job.Name ?? "", job.QueueId ?? "", job.QueueAlias, job.Creator ?? "", job.Source ?? "",
            job.Created, job.Finished,
            workItems.Count, failed, passed, inProgress,
            string.IsNullOrEmpty(job.DockerTag) ? null : job.DockerTag);

        static WorkItemResult CreatePassedResult(IWorkItemSummary summary, string resolvedJobId)
            => new(summary.Name, 0, null, null, null, BuildConsoleLogUrl(resolvedJobId, summary.Name), null);

        async Task<WorkItemResult> CreateDetailedResultAsync(
            IWorkItemSummary summary,
            string resolvedJobId,
            SemaphoreSlim detailSemaphore,
            CancellationToken ct)
        {
            await detailSemaphore.WaitAsync(ct);
            try
            {
                var details = await ClassifyHelixApiAsync(
                    () => _api.GetWorkItemDetailsAsync(summary.Name, resolvedJobId, ct),
                    "get_helix_work_item",
                    HelixAcquisition.Resource(("jobId", resolvedJobId), ("workItem", summary.Name)),
                    ct);
                TimeSpan? duration = (details.Started.HasValue && details.Finished.HasValue)
                    ? details.Finished.Value - details.Started.Value
                    : null;
                var exitCode = details.ExitCode ?? -1;
                bool isCompleted = details.ExitCode.HasValue;
                FailureCategory? category = isCompleted && exitCode != 0
                    ? ClassifyFailure(exitCode, details.State, duration, summary.Name)
                    : null;
                return new WorkItemResult(
                    summary.Name,
                    exitCode,
                    details.State,
                    details.MachineName,
                    duration,
                    BuildConsoleLogUrl(resolvedJobId, summary.Name),
                    category,
                    IsCompleted: isCompleted);
            }
            finally
            {
                detailSemaphore.Release();
            }
        }

        static string BuildConsoleLogUrl(string resolvedJobId, string workItemName)
            => $"https://helix.dot.net/api/2019-06-17/jobs/{resolvedJobId}/workitems/{workItemName}/console";
    }

    private static bool IsMissingJobPlaceholder(
        IJobDetails job,
        string jobId,
        IReadOnlyList<IWorkItemSummary> workItems)
        => workItems.Count == 0
            && string.Equals(job.Name, jobId, StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(job.QueueId)
            && string.IsNullOrEmpty(job.QueueAlias)
            && string.IsNullOrEmpty(job.Creator)
            && string.IsNullOrEmpty(job.Source)
            && string.IsNullOrEmpty(job.Created)
            && string.IsNullOrEmpty(job.Finished);

    /// <summary>Represents an uploaded file from a Helix work item.</summary>
    public record FileEntry(string Name, string Uri);

    /// <summary>
    /// List uploaded files for a work item using the <c>ListFiles</c> endpoint.
    /// This avoids the broken URIs from the <c>Details</c> endpoint (dnceng#6072).
    /// </summary>
    /// <param name="jobId">Helix job ID (GUID) or full Helix URL.</param>
    /// <param name="workItem">Work item name.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A list of <see cref="FileEntry"/> with name, URI, and type tags.</returns>
    /// <exception cref="HelixException">Thrown when the work item is not found or the API is unreachable.</exception>
    public async Task<List<FileEntry>> GetWorkItemFilesAsync(string jobId, string workItem, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        var id = HelixIdResolver.ResolveJobId(jobId);

        try
        {
            var files = await _api.ListWorkItemFilesAsync(workItem, id, cancellationToken);
            return files.Select(f => new FileEntry(
                f.Name, AcquisitionRedaction.RedactUrlWithQueryMarker(f.Link ?? "")
            )).ToList();
        }
        catch (HttpRequestException ex)
        {
            throw HelixAcquisition.FromHttp(ex, "list_helix_work_item_files", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (RestApiException ex)
        {
            throw HelixAcquisition.FromRestApi(ex, "list_helix_work_item_files", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw HelixAcquisition.Timeout(ex, "list_helix_work_item_files", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
    }

    /// <summary>Download a work item's console log to a temp file on disk.</summary>
    /// <param name="jobId">Helix job ID (GUID) or full Helix URL.</param>
    /// <param name="workItem">Work item name.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The absolute path of the downloaded log file.</returns>
    /// <exception cref="HelixException">Thrown when the log is not found or the API is unreachable.</exception>
    public async Task<string> DownloadConsoleLogAsync(string jobId, string workItem, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        var id = HelixIdResolver.ResolveJobId(jobId);

        try
        {
            await using var stream = await _api.GetConsoleLogAsync(workItem, id, cancellationToken);
            var safeName = CacheSecurity.SanitizePathSegment(workItem);
            var idPrefix = id.Length >= 8 ? id[..8] : id;
            var path = Path.Combine(Path.GetTempPath(), $"helix-{idPrefix}-{safeName}.txt");
            CacheSecurity.ValidatePathWithinRoot(path, Path.GetTempPath());
            await using var file = File.Create(path);
            await stream.CopyToAsync(file, cancellationToken);
            return path;
        }
        catch (HttpRequestException ex)
        {
            throw HelixAcquisition.FromHttp(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (RestApiException ex)
        {
            throw HelixAcquisition.FromRestApi(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw HelixAcquisition.Timeout(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
    }

    /// <summary>Get console log content as a string, optionally returning only the last N lines.</summary>
    /// <param name="jobId">Helix job ID (GUID) or full Helix URL.</param>
    /// <param name="workItem">Work item name.</param>
    /// <param name="tailLines">If set, return only the last N lines.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The console log text (full or tailed) with SAS signatures redacted; line structure is unchanged.</returns>
    /// <exception cref="HelixException">Thrown when the log is not found or the API is unreachable.</exception>
    public async Task<string> GetConsoleLogContentAsync(string jobId, string workItem, int? tailLines = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        var id = HelixIdResolver.ResolveJobId(jobId);

        try
        {
            await using var stream = await _api.GetConsoleLogAsync(workItem, id, cancellationToken);
            using var reader = new StreamReader(stream);
            var content = await reader.ReadToEndAsync(cancellationToken);

            if (tailLines.HasValue)
                content = StringHelpers.TailLines(content, tailLines.Value);

            return SasSignatureRedactor.Redact(content);
        }
        catch (HttpRequestException ex)
        {
            throw HelixAcquisition.FromHttp(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (RestApiException ex)
        {
            throw HelixAcquisition.FromRestApi(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw HelixAcquisition.Timeout(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
        catch (IOException ex)
        {
            // The stream copy/read (not the initial SDK call) failed mid-body — e.g. a
            // connection reset while streaming the console log content.
            throw HelixAcquisition.Transport(ex, "get_helix_console_log", HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)));
        }
    }

    /// <summary>A work item and the matching files it contains.</summary>
    public record FileSearchResult(string WorkItem, List<FileEntry> Files);
    
    /// <summary>Result of a file search across work items, with truncation metadata.</summary>
    public record FindFilesResults(List<FileSearchResult> Results, bool Truncated, int TotalWorkItems);

    /// <summary>Scan work items in a job to find files matching a pattern.</summary>
    /// <param name="jobId">Helix job ID (GUID) or full Helix URL.</param>
    /// <param name="pattern">File name or glob pattern (e.g., <c>*.binlog</c>). Default: all files.</param>
    /// <param name="maxItems">Maximum number of work items to scan (default 30).</param>
    /// <param name="workItem">Optional work item name. When provided, scopes the search to that single work item instead of scanning up to <paramref name="maxItems"/> work items.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A <see cref="FindFilesResults"/> envelope containing matched work items plus truncation metadata.</returns>
    /// <exception cref="HelixException">Thrown when the job is not found or the API is unreachable.</exception>
    public async Task<FindFilesResults> FindFilesAsync(string jobId, string pattern = "*", int maxItems = 30, IProgress<ProgressUpdate>? progress = null, string? workItem = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var id = HelixIdResolver.ResolveJobId(jobId);

        // Single-work-item fast path: skip listing all work items.
        if (!string.IsNullOrWhiteSpace(workItem))
        {
            progress?.Report(new ProgressUpdate(0, 1, $"Scanning work item '{workItem}'"));
            var files = await GetWorkItemFilesAsync(id, workItem, cancellationToken);
            var matching = files
                .Where(f => MatchesPattern(f.Name, pattern))
                .ToList();
            var results = matching.Count > 0
                ? [new FileSearchResult(workItem, matching)]
                : new List<FileSearchResult>();
            progress?.Report(new ProgressUpdate(1, 1, $"Scanned 1 work item ({results.Count} match(es))"));
            return new FindFilesResults(results, Truncated: false, TotalWorkItems: 1);
        }

        var allWorkItems = await ClassifyHelixApiAsync(
            () => _api.ListWorkItemsAsync(id, cancellationToken),
            "list_helix_work_items",
            HelixAcquisition.Resource(("jobId", id)),
            cancellationToken);
        var totalWorkItems = allWorkItems.Count;
        var toScan = allWorkItems.Take(maxItems).ToList();
        var scanResults = new List<FileSearchResult>();

        int total = toScan.Count;
        int step = ProgressReporter.ItemStep(total);
        progress?.Report(new ProgressUpdate(0, total,
            total == 0 ? "No work items to scan" : $"Scanning {total} work item(s)"));

        int scanned = 0;
        foreach (var wi in toScan)
        {
            var files = await ClassifyHelixApiAsync(
                () => _api.ListWorkItemFilesAsync(wi.Name, id, cancellationToken),
                "list_helix_work_item_files",
                HelixAcquisition.Resource(("jobId", id), ("workItem", wi.Name)),
                cancellationToken);
            var matching = files
                .Where(f => MatchesPattern(f.Name, pattern))
                .Select(f => new FileEntry(f.Name, AcquisitionRedaction.RedactUrlWithQueryMarker(f.Link ?? "")))
                .ToList();
            if (matching.Count > 0)
                scanResults.Add(new FileSearchResult(wi.Name, matching));

            scanned++;
            if (progress is not null && (scanned % step == 0 || scanned == total))
            {
                progress.Report(new ProgressUpdate(scanned, total,
                    $"Scanned {scanned} of {total} work item(s) ({scanResults.Count} match(es))"));
            }
        }

        return new FindFilesResults(scanResults, totalWorkItems > maxItems, totalWorkItems);
    }

    /// <summary>Scan work items in a job to find which ones contain binlog files.</summary>
    public Task<FindFilesResults> FindBinlogsAsync(string jobId, int maxItems = 30, CancellationToken cancellationToken = default)
        => FindFilesAsync(jobId, "*.binlog", maxItems, progress: null, cancellationToken: cancellationToken);

    /// <summary>Download files matching a pattern from a work item to a temp directory.</summary>
    /// <param name="jobId">Helix job ID (GUID) or full Helix URL.</param>
    /// <param name="workItem">Work item name.</param>
    /// <param name="pattern">File name or glob pattern (e.g., <c>*.binlog</c>). Default: all files.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>List of absolute paths of downloaded files, or empty if no matches.</returns>
    /// <exception cref="HelixException">Thrown when the work item is not found or the API is unreachable.</exception>
    public async Task<List<string>> DownloadFilesAsync(string jobId, string workItem, string pattern = "*", IProgress<ProgressUpdate>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        var id = HelixIdResolver.ResolveJobId(jobId);

        var files = await ClassifyHelixApiAsync(
            () => _api.ListWorkItemFilesAsync(workItem, id, cancellationToken),
            "list_helix_work_item_files",
            HelixAcquisition.Resource(("jobId", id), ("workItem", workItem), ("pattern", pattern)),
            cancellationToken);
        var matching = files.Where(f => MatchesPattern(f.Name, pattern)).ToList();

        if (matching.Count == 0)
        {
            if (!HlxNameGlob.HasWildcard(pattern))
            {
                await using var missingProbe = await ClassifyHelixApiAsync(
                    () => _api.GetFileAsync(pattern, workItem, id, cancellationToken),
                    "download_helix_file",
                    HelixAcquisition.Resource(("jobId", id), ("workItem", workItem), ("fileName", pattern)),
                    cancellationToken);
            }
            return [];
        }

        var idPrefix = id.Length >= 8 ? id[..8] : id;
        var outDir = Path.Combine(Path.GetTempPath(), $"helix-{idPrefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outDir);
        var paths = new List<string>();

        int total = matching.Count;
        progress?.Report(new ProgressUpdate(0, total, $"Downloading {total} file(s)"));

        int done = 0;
        foreach (var f in matching)
        {
            await using var stream = await ClassifyHelixApiAsync(
                () => _api.GetFileAsync(f, workItem, id, cancellationToken),
                "download_helix_file",
                HelixAcquisition.Resource(("jobId", id), ("workItem", workItem), ("fileName", f.Name)),
                cancellationToken);
            var safeName = CacheSecurity.SanitizePathSegment(Path.GetFileName(f.Name));
            var outPath = Path.Combine(outDir, safeName);
            CacheSecurity.ValidatePathWithinRoot(outPath, outDir);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            await using var file = File.Create(outPath);
            await stream.CopyToAsync(file, cancellationToken);
            paths.Add(outPath);

            done++;
            progress?.Report(new ProgressUpdate(done, total,
                $"Downloaded {done} of {total} file(s): {safeName}"));
        }

        return paths;
    }

    private const int MaxDownloadRedirects = 5;

    /// <summary>
    /// Returns true when <paramref name="uri"/> is an https URL on a host Helix serves work-item
    /// files from: the Helix API (<c>helix.dot.net</c>) or Azure Blob Storage result containers.
    /// </summary>
    public static bool IsAllowedDownloadUrl(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
            return false;
        if (uri.HostNameType != UriHostNameType.Dns)
            return false;
        var host = uri.IdnHost.TrimEnd('.');
        return host.Equals("helix.dot.net", StringComparison.OrdinalIgnoreCase)
            || (host.EndsWith(".blob.core.windows.net", StringComparison.OrdinalIgnoreCase)
                && host.Length > ".blob.core.windows.net".Length);
    }

    private static void EnsureAllowedDownloadUrl(Uri uri, string paramName)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            throw new ArgumentException($"Only HTTPS URLs are supported. Got scheme '{uri.Scheme}'.", paramName);
        if (!IsAllowedDownloadUrl(uri))
            throw new ArgumentException(
                $"URL '{AcquisitionRedaction.RedactUrlWithQueryMarker(uri.OriginalString)}' is not an allowed Helix file URL. " +
                "Only https URLs on helix.dot.net or *.blob.core.windows.net are supported.",
                paramName);
    }

    /// <summary>Download a file from a direct Helix file URL (helix.dot.net or Azure blob storage) to a temp file.</summary>
    /// <param name="url">Direct https file URL on helix.dot.net or *.blob.core.windows.net. Redirects are only followed to the same allowlist.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The absolute path of the downloaded file.</returns>
    /// <exception cref="ArgumentException">Thrown when the URL or a redirect target is not an allowed Helix file URL.</exception>
    /// <exception cref="HelixException">Thrown when the download fails.</exception>
    public async Task<string> DownloadFromUrlAsync(string url, IProgress<ProgressUpdate>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var redactedUrl = AcquisitionRedaction.RedactUrlWithQueryMarker(url);

        try
        {
            var uri = new Uri(url);
            EnsureAllowedDownloadUrl(uri, nameof(url));
            var fileName = Uri.UnescapeDataString(uri.Segments[^1]);
            var safeName = CacheSecurity.SanitizePathSegment(Path.GetFileName(fileName));
            var path = Path.Combine(Path.GetTempPath(), $"helix-download-{safeName}");
            CacheSecurity.ValidatePathWithinRoot(path, Path.GetTempPath());

            // Follow redirects manually so every hop is held to the same host allowlist.
            HttpResponseMessage response;
            var current = uri;
            var redirects = 0;
            while (true)
            {
                response = await _httpClient.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                var finalUri = response.RequestMessage?.RequestUri;
                if (finalUri is not null && finalUri != current && !IsAllowedDownloadUrl(finalUri))
                {
                    response.Dispose();
                    EnsureAllowedDownloadUrl(finalUri, nameof(url));
                }

                var status = (int)response.StatusCode;
                if (status is < 300 or > 399 || response.Headers.Location is null)
                    break;

                var location = response.Headers.Location;
                response.Dispose();
                if (++redirects > MaxDownloadRedirects)
                    throw new ArgumentException($"Too many redirects while downloading '{redactedUrl}'.", nameof(url));
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                EnsureAllowedDownloadUrl(current, nameof(url));
            }

            using (response)
            {
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength;
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var file = File.Create(path);

                await ProgressReporter.CopyToWithProgressAsync(
                    stream,
                    file,
                    totalBytes,
                    (copied, total) => total is not null
                        ? $"Downloaded {ProgressReporter.FormatMB(copied)} of {ProgressReporter.FormatMB(total.Value)} ({safeName})"
                        : $"Downloaded {ProgressReporter.FormatMB(copied)} ({safeName})",
                    progress,
                    cancellationToken);
            }

            return path;
        }
        catch (HttpRequestException ex)
        {
            throw HelixAcquisition.FromHttp(ex, "download_url", HelixAcquisition.Resource(("url", url)));
        }
        catch (RestApiException ex)
        {
            throw HelixAcquisition.FromRestApi(ex, "download_url", HelixAcquisition.Resource(("url", url)));
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException ex)
        {
            throw HelixAcquisition.Timeout(ex, "download_url", HelixAcquisition.Resource(("url", url)));
        }
    }

    /// <summary>Detailed information about a single work item.</summary>
    public record WorkItemDetail(
        string Name, int ExitCode, string? State, string? MachineName,
        TimeSpan? Duration, string ConsoleLogUrl, List<FileEntry> Files, FailureCategory? FailureCategory,
        bool IsCompleted = true);

    /// <summary>Get detailed info about a single work item including its files.</summary>
    public async Task<WorkItemDetail> GetWorkItemDetailAsync(string jobId, string workItem, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        var id = HelixIdResolver.ResolveJobId(jobId);

        var detailsTask = ClassifyHelixApiAsync(
            () => _api.GetWorkItemDetailsAsync(workItem, id, cancellationToken),
            "get_helix_work_item",
            HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)),
            cancellationToken);
        var filesTask = ClassifyHelixApiAsync(
            () => _api.ListWorkItemFilesAsync(workItem, id, cancellationToken),
            "list_helix_work_item_files",
            HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)),
            cancellationToken);
        await Task.WhenAll(detailsTask, filesTask);

        var details = detailsTask.Result;
        var files = filesTask.Result;

        TimeSpan? duration = (details.Started.HasValue && details.Finished.HasValue)
            ? details.Finished.Value - details.Started.Value
            : null;
        var consoleLogUrl = $"https://helix.dot.net/api/2019-06-17/jobs/{id}/workitems/{workItem}/console";
        var fileEntries = files.Select(f => new FileEntry(
            f.Name, AcquisitionRedaction.RedactUrlWithQueryMarker(f.Link ?? "")
        )).ToList();

        var exitCode = details.ExitCode ?? -1;
        bool isCompleted = details.ExitCode.HasValue;
        FailureCategory? category = isCompleted && exitCode != 0
            ? ClassifyFailure(exitCode, details.State, duration, workItem)
            : null;

        return new WorkItemDetail(workItem, exitCode, details.State, details.MachineName, duration, consoleLogUrl, fileEntries, category, IsCompleted: isCompleted);
    }

    /// <summary>Summary for multiple jobs.</summary>
    public record BatchJobSummary(List<JobSummary> Jobs, int TotalFailed, int TotalPassed, int TotalInProgress);

    /// <summary>Maximum number of jobs allowed in a single batch status request.</summary>
    internal const int MaxBatchSize = 50;

    /// <summary>Get status for multiple jobs in parallel.</summary>
    public async Task<BatchJobSummary> GetBatchStatusAsync(IEnumerable<string> jobIds, CancellationToken cancellationToken = default)
    {
        var idList = jobIds.ToList();
        if (idList.Count == 0)
            throw new ArgumentException("At least one job ID is required.", nameof(jobIds));
        if (idList.Count > MaxBatchSize)
            throw new ArgumentException($"Batch size {idList.Count} exceeds the maximum of {MaxBatchSize} jobs.", nameof(jobIds));

        var semaphore = new SemaphoreSlim(5);
        var tasks = idList.Select(async jobId =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                return await GetJobStatusAsync(jobId, cancellationToken);
            }
            finally { semaphore.Release(); }
        }).ToList();

        var results = await Task.WhenAll(tasks);
        var jobs = results.ToList();
        var totalFailed = jobs.Sum(j => j.Failed.Count);
        var totalPassed = jobs.Sum(j => j.Passed.Count);
        var totalInProgress = jobs.Sum(j => j.InProgress.Count);

        return new BatchJobSummary(jobs, totalFailed, totalPassed, totalInProgress);
    }

    /// <summary>Classify a work item failure based on available signals.</summary>
    public static FailureCategory ClassifyFailure(int exitCode, string? state, TimeSpan? duration, string? workItemName)
    {
        // 1. Timeout
        if (state != null && (state == "Timed Out" || state.Contains("timeout", StringComparison.OrdinalIgnoreCase)))
            return FailureCategory.Timeout;

        // 2. Crash (exit code < 0 or >= 128 on Unix signals)
        if (exitCode < 0 || exitCode >= 128)
        {
            // Special case: exitCode == -1 and state not set → Unknown
            if (exitCode == -1 && string.IsNullOrEmpty(state))
                return FailureCategory.Unknown;
            return FailureCategory.Crash;
        }

        // 3. exitCode == 1 and workItemName contains "build" → BuildFailure
        if (exitCode == 1 && workItemName != null && workItemName.Contains("build", StringComparison.OrdinalIgnoreCase))
            return FailureCategory.BuildFailure;

        // 4. exitCode == 1 and (workItemName contains "test" or ends with ".dll") → TestFailure
        if (exitCode == 1 && workItemName != null &&
            (workItemName.Contains("test", StringComparison.OrdinalIgnoreCase) ||
             workItemName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            return FailureCategory.TestFailure;

        // 5. state contains "error" or "fail" (case insensitive) → InfrastructureError
        if (state != null &&
            (state.Contains("error", StringComparison.OrdinalIgnoreCase) ||
             state.Contains("fail", StringComparison.OrdinalIgnoreCase)))
            return FailureCategory.InfrastructureError;

        // 6. exitCode == 1 → TestFailure (default for exit code 1)
        if (exitCode == 1)
            return FailureCategory.TestFailure;

        // 7. exitCode != 0 → Unknown
        if (exitCode != 0)
            return FailureCategory.Unknown;

        // 8. Everything else → Unknown
        return FailureCategory.Unknown;
    }

    /// <summary>Whether file content search is disabled by configuration.</summary>
    public static bool IsFileSearchDisabled => StringHelpers.IsFileSearchDisabled;

    /// <summary>Maximum file size allowed for content search (50 MB).</summary>
    internal const long MaxSearchFileSizeBytes = 50 * 1024 * 1024;

    /// <summary>Parsed test result from a TRX or xUnit XML file.</summary>
    public record TrxTestResult(string TestName, string Outcome, string? Duration, string? ComputerName, string? ErrorMessage, string? StackTrace);

    /// <summary>Summary of parsed test results from a TRX or xUnit XML file.</summary>
    public record TrxParseResult(string FileName, int TotalTests, int Passed, int Failed, int Skipped, List<TrxTestResult> Results);

    private enum TestFileFormat { Trx, Xunit, Unknown }

    private static readonly XmlReaderSettings s_trxReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 0,
        MaxCharactersInDocument = 50_000_000,
        Async = true
    };

    /// <summary>Search a work item's console log for lines matching a pattern.</summary>
    public async Task<LogSearchResult> SearchConsoleLogAsync(
        string jobId, string workItem, string pattern,
        int contextLines = 0, int maxMatches = 50,
        CancellationToken cancellationToken = default)
    {
        if (IsFileSearchDisabled)
            throw new InvalidOperationException("File content search is disabled by configuration.");

        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        // Stream directly to memory instead of writing to disk then reading back. The content is
        // already SAS-redacted, so the pattern is matched against redacted text.
        var content = await GetConsoleLogContentAsync(jobId, workItem, tailLines: null, cancellationToken);
        // Split handling CRLF/CR/LF, strip \r, and omit trailing empty element from final newline
        var allLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (allLines.Length > 1 && allLines[^1].Length == 0)
            allLines = allLines[..^1];
        return TextSearchHelper.SearchLines(workItem, allLines, pattern, contextLines, maxMatches);
    }

    /// <summary>Search a work item's uploaded file for lines matching a pattern.</summary>
    public async Task<FileContentSearchResult> SearchFileAsync(
        string jobId, string workItem, string fileName, string pattern,
        int contextLines = 0, int maxMatches = 50,
        CancellationToken cancellationToken = default)
    {
        if (IsFileSearchDisabled)
            throw new InvalidOperationException("File content search is disabled by configuration.");

        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);

        var downloadedPaths = await DownloadFilesAsync(jobId, workItem, fileName, progress: null, cancellationToken);
        if (downloadedPaths.Count == 0)
            throw new HelixException($"File '{fileName}' not found in work item '{workItem}'.");

        var filePath = downloadedPaths[0];
        try
        {
            // Check file size
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length > MaxSearchFileSizeBytes)
                throw new HelixException($"File '{fileName}' is {fileInfo.Length / (1024 * 1024)}MB which exceeds the {MaxSearchFileSizeBytes / (1024 * 1024)}MB search limit.");

            // Check for binary content (null byte in first 8KB)
            var buffer = new byte[Math.Min(8192, fileInfo.Length)];
            await using (var fs = File.OpenRead(filePath))
            {
                _ = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            }
            if (Array.IndexOf(buffer, (byte)0) >= 0)
                return new FileContentSearchResult(fileName, [], 0, false, true);

            var allLines = await File.ReadAllLinesAsync(filePath, cancellationToken);
            // Redact before searching so patterns cannot match signature values; one line in, one line out.
            for (var i = 0; i < allLines.Length; i++)
                allLines[i] = SasSignatureRedactor.Redact(allLines[i]);
            var searchResult = TextSearchHelper.SearchLines(fileName, allLines, pattern, contextLines, maxMatches);

            return new FileContentSearchResult(fileName, searchResult.Matches, searchResult.TotalLines, searchResult.Truncated, false);
        }
        finally
        {
            foreach (var p in downloadedPaths)
            {
                try { File.Delete(p); } catch { }
            }
        }
    }

    private static TrxParseResult ParseTrxFile(string filePath, string fileName, bool includePassed, int maxResults)
    {
        using var fileStream = File.OpenRead(filePath);
        using var reader = XmlReader.Create(fileStream, s_trxReaderSettings);

        var doc = XDocument.Load(reader);
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

        var unitTestResults = doc.Descendants(ns + "UnitTestResult").ToList();

        int passed = 0, failed = 0, skipped = 0;
        var results = new List<TrxTestResult>();

        foreach (var utr in unitTestResults)
        {
            var testName = utr.Attribute("testName")?.Value ?? "Unknown";
            var outcome = utr.Attribute("outcome")?.Value ?? "Unknown";
            var duration = utr.Attribute("duration")?.Value;
            var computerName = utr.Attribute("computerName")?.Value;

            switch (outcome.ToLowerInvariant())
            {
                case "passed": passed++; break;
                case "failed": failed++; break;
                default: skipped++; break;
            }

            // Extract error info for failed tests
            string? errorMessage = null;
            string? stackTrace = null;
            if (outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase))
            {
                var errorInfo = utr.Element(ns + "Output")?.Element(ns + "ErrorInfo");
                errorMessage = errorInfo?.Element(ns + "Message")?.Value;
                stackTrace = errorInfo?.Element(ns + "StackTrace")?.Value;

                // Truncate error message at 500 chars
                if (errorMessage?.Length > 500)
                    errorMessage = errorMessage[..500] + "... (truncated)";
                if (stackTrace?.Length > 1000)
                    stackTrace = stackTrace[..1000] + "... (truncated)";
            }

            // Include test based on filter and limit
            bool shouldInclude = outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase) ||
                                (!outcome.Equals("Passed", StringComparison.OrdinalIgnoreCase)) || // always include non-pass/non-fail
                                includePassed;

            if (shouldInclude && results.Count < maxResults)
                results.Add(new TrxTestResult(testName, outcome, duration, computerName, errorMessage, stackTrace));
        }

        return new TrxParseResult(fileName, unitTestResults.Count, passed, failed, skipped, results);
    }

    /// <summary>Detect whether an XML file is TRX or xUnit format by inspecting the root element.</summary>
    private static TestFileFormat DetectTestFileFormat(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        using var reader = XmlReader.Create(stream, s_trxReaderSettings);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                // TRX files have root element "TestRun" in the VS TeamTest namespace
                if (reader.LocalName == "TestRun")
                    return TestFileFormat.Trx;
                // xUnit XML files have root element "assemblies" or "assembly"
                if (reader.LocalName is "assemblies" or "assembly")
                    return TestFileFormat.Xunit;
                return TestFileFormat.Unknown;
            }
        }
        return TestFileFormat.Unknown;
    }

    /// <summary>Parse an xUnit XML result file.</summary>
    private static TrxParseResult ParseXunitFile(string filePath, string fileName, bool includePassed, int maxResults)
    {
        using var fileStream = File.OpenRead(filePath);
        using var reader = XmlReader.Create(fileStream, s_trxReaderSettings);

        var doc = XDocument.Load(reader);

        // xUnit XML format: <assemblies><assembly><collection><test> ...
        // Or just <assembly><collection><test> ... (single assembly)
        var tests = doc.Descendants("test").ToList();

        int passed = 0, failed = 0, skipped = 0;
        var results = new List<TrxTestResult>();

        foreach (var test in tests)
        {
            var testName = test.Attribute("name")?.Value ?? "Unknown";
            var result = test.Attribute("result")?.Value ?? "Unknown";
            var time = test.Attribute("time")?.Value;

            // Normalize xUnit result values to TRX-style outcomes
            var outcome = result switch
            {
                "Pass" => "Passed",
                "Fail" => "Failed",
                "Skip" => "Skipped",
                "NotRun" => "NotRun",
                _ => result
            };

            switch (outcome.ToLowerInvariant())
            {
                case "passed": passed++; break;
                case "failed": failed++; break;
                case "notrun": skipped++; break;
                default: skipped++; break;
            }

            string? errorMessage = null;
            string? stackTrace = null;
            if (outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase))
            {
                var failure = test.Element("failure");
                errorMessage = failure?.Element("message")?.Value;
                stackTrace = failure?.Element("stack-trace")?.Value;

                if (errorMessage?.Length > 500)
                    errorMessage = errorMessage[..500] + "... (truncated)";
                if (stackTrace?.Length > 1000)
                    stackTrace = stackTrace[..1000] + "... (truncated)";
            }

            // For skipped tests, capture the reason
            if (outcome.Equals("Skipped", StringComparison.OrdinalIgnoreCase) && errorMessage == null)
            {
                errorMessage = test.Element("reason")?.Value;
                if (errorMessage?.Length > 500)
                    errorMessage = errorMessage[..500] + "... (truncated)";
            }

            bool shouldInclude = outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase) ||
                                 (!outcome.Equals("Passed", StringComparison.OrdinalIgnoreCase)) ||
                                 includePassed;

            if (shouldInclude && results.Count < maxResults)
            {
                // xUnit uses seconds as a decimal; format as duration string
                var duration = time != null ? $"{time}s" : null;
                results.Add(new TrxTestResult(testName, outcome, duration, null, errorMessage, stackTrace));
            }
        }

        return new TrxParseResult(fileName, tests.Count, passed, failed, skipped, results);
    }

    /// <summary>Parse a test result file, auto-detecting format (TRX or xUnit XML).</summary>
    private static TrxParseResult? TryParseTestFile(string filePath, string fileName, bool includePassed, int maxResults)
    {
        var format = DetectTestFileFormat(filePath);
        return format switch
        {
            TestFileFormat.Trx => ParseTrxFile(filePath, fileName, includePassed, maxResults),
            TestFileFormat.Xunit => ParseXunitFile(filePath, fileName, includePassed, maxResults),
            _ => null
        };
    }

    /// <summary>Patterns used to discover test result files in work item file lists, in priority order.</summary>
    /// <remarks>
    /// Synced with arcade canonical list from LocalTestResultsReader.cs (dotnet/arcade, 2026-06-25):
    ///   *.trx, testResults.xml, test-results.xml, test_results.xml, junit-results.xml, junitresults.xml
    /// We additionally keep *.testResults.xml.txt and testResults.xml.txt which are CoreCLR-specific
    /// XUnitWrapperGenerator patterns not in the arcade canonical list but observed in production CI output.
    ///
    /// NOTE (2026-06-25): arcade PR #16774 added portable JSON test-result output from the Helix reporter.
    /// This is NOT yet picked up by arcade's canonical LooksLikeTestResultFile filter (.trx + *Results.xml + junit*.xml).
    /// When JSON reporter blobs appear in production CI output, add to this list and update the parser.
    /// </remarks>
    internal static readonly string[] TestResultFilePatterns =
    [
        "*.trx",                     // VSTest / dotnet test TRX files (arcade canonical)
        "testResults.xml",           // XHarness / xUnit XML exact name (arcade canonical)
        "test-results.xml",          // xUnit/NUnit variant (arcade canonical)
        "test_results.xml",          // xUnit/NUnit variant (arcade canonical)
        "junit-results.xml",         // JUnit XML (arcade canonical)
        "junitresults.xml",          // JUnit XML alternate name (arcade canonical)
        "*.testResults.xml.txt",     // CoreCLR XUnitWrapperGenerator pattern (helix.mcp empirical; not in arcade canonical)
        "testResults.xml.txt",       // CoreCLR variant exact name (helix.mcp empirical; not in arcade canonical)
    ];

    /// <summary>Check whether a file name matches any known test result pattern.</summary>
    public static bool IsTestResultFile(string fileName)
    {
        foreach (var pattern in TestResultFilePatterns)
        {
            if (MatchesTestResultPattern(fileName, pattern))
                return true;
        }
        return false;
    }

    /// <summary>Match a file name against a test result pattern (supports *.ext and exact name).</summary>
    private static bool MatchesTestResultPattern(string fileName, string pattern)
    {
        if (pattern.StartsWith("*."))
            return fileName.AsSpan().EndsWith(pattern.AsSpan(1), StringComparison.OrdinalIgnoreCase);
        return fileName.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parse test result files (TRX or xUnit XML) from a Helix work item.</summary>
    public async Task<List<TrxParseResult>> ParseTrxResultsAsync(
        string jobId, string workItem, string? fileName = null,
        bool includePassed = false, int maxResults = 200,
        CancellationToken cancellationToken = default)
    {
        if (IsFileSearchDisabled)
            throw new InvalidOperationException("File content search is disabled by configuration.");

        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workItem);

        if (fileName != null)
        {
            // Specific file requested — download and auto-detect format
            var downloadedPaths = await DownloadFilesAsync(jobId, workItem, fileName, progress: null, cancellationToken);
            if (downloadedPaths.Count == 0)
                throw new HelixException($"File '{fileName}' not found in work item '{workItem}'.");

            return ParseDownloadedFiles(downloadedPaths, fileName, includePassed, maxResults);
        }

        // Auto-discovery: get file list once and find all test result files
        var id = HelixIdResolver.ResolveJobId(jobId);
        var allFiles = (await ClassifyHelixApiAsync(
            () => _api.ListWorkItemFilesAsync(workItem, id, cancellationToken),
            "list_helix_work_item_files",
            HelixAcquisition.Resource(("jobId", id), ("workItem", workItem)),
            cancellationToken)).ToList();

        // Find test result files matching known patterns
        var testResultFiles = allFiles.Where(f => IsTestResultFile(f.Name)).ToList();

        if (testResultFiles.Count > 0)
        {
            // Download and parse discovered test result files
            var downloadedPaths = await DownloadMatchingFilesAsync(testResultFiles, workItem, id, cancellationToken);

            // TRX files are parsed strictly; other formats use best-effort
            var trxPaths = downloadedPaths.Where(p => p.EndsWith(".trx", StringComparison.OrdinalIgnoreCase)).ToList();
            var otherPaths = downloadedPaths.Where(p => !p.EndsWith(".trx", StringComparison.OrdinalIgnoreCase)).ToList();

            var results = new List<TrxParseResult>();

            if (trxPaths.Count > 0)
                results.AddRange(ParseDownloadedFiles(trxPaths, null, includePassed, maxResults));

            if (otherPaths.Count > 0)
                results.AddRange(ParseDownloadedFilesBestEffort(otherPaths, includePassed, maxResults));

            if (results.Count > 0)
                return results;
        }

        // Build a helpful error message — filter out noise (hash-named .log files)
        var fileNames = allFiles.Select(f => f.Name).ToList();
        var patternsSearched = string.Join(", ", TestResultFilePatterns);

        // Identify useful files vs noise
        var crashArtifacts = fileNames.Where(f =>
            f.StartsWith("core.", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) ||
            f.Contains("crashdump", StringComparison.OrdinalIgnoreCase)).ToList();
        var usefulFiles = fileNames.Where(f =>
            IsTestResultFile(f) ||
            (f.StartsWith("vstest.", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) ||
            f.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase) ||
            f.StartsWith("core.", StringComparison.OrdinalIgnoreCase) ||
            f.Contains("crashdump", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".binlog", StringComparison.OrdinalIgnoreCase)).ToList();

        var message = $"No structured test-result files found in work item '{workItem}'. Searched for: {patternsSearched}.";
        message += " Helix-hosted structured results are absent or not expected for many repos.";

        if (crashArtifacts.Count > 0)
        {
            message += $" ⚠️ Crash artifacts detected: {string.Join(", ", crashArtifacts)}. The test host may have crashed. Try helix_search with pattern 'exit code' or 'SIGABRT'.";
        }
        else if (usefulFiles.Count > 0)
        {
            message += $" Available files: {string.Join(", ", usefulFiles)}. These help with log/crash investigation, not structured result parsing.";
        }
        else if (fileNames.Count > 0)
        {
            message += $" {fileNames.Count} files found (mostly .log files).";
        }
        else
        {
            message += " The work item has no uploaded files.";
        }

        message += " For structured per-test results, use azdo_test_runs + azdo_test_results.";
        message += " For console-log investigation, use helix_search with repo-specific patterns such as '[FAIL]', '  Failed' (2 leading spaces), 'Error Message:', or 'exit code'.";
        message += " Call helix_ci_guide with the repo name to confirm whether Helix-hosted results are expected and which search pattern fits this repo.";

        throw new HelixException(message);
    }

    /// <summary>Download specific files from a work item's file list.</summary>
    private async Task<List<string>> DownloadMatchingFilesAsync(
        List<IWorkItemFile> files, string workItem, string jobId,
        CancellationToken cancellationToken)
    {
        var idPrefix = jobId.Length >= 8 ? jobId[..8] : jobId;
        var outDir = Path.Combine(Path.GetTempPath(), $"helix-{idPrefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outDir);
        var paths = new List<string>();

        foreach (var f in files)
        {
            await using var stream = await ClassifyHelixApiAsync(
                () => _api.GetFileAsync(f, workItem, jobId, cancellationToken),
                "download_helix_file",
                HelixAcquisition.Resource(("jobId", jobId), ("workItem", workItem), ("fileName", f.Name)),
                cancellationToken);
            var safeName = CacheSecurity.SanitizePathSegment(Path.GetFileName(f.Name));
            var outPath = Path.Combine(outDir, safeName);
            CacheSecurity.ValidatePathWithinRoot(outPath, outDir);
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            await using var file = File.Create(outPath);
            await stream.CopyToAsync(file, cancellationToken);
            paths.Add(outPath);
        }

        return paths;
    }

    /// <summary>Parse downloaded files strictly — XmlException propagates (preserves XXE detection on .trx).</summary>
    private static List<TrxParseResult> ParseDownloadedFiles(
        List<string> downloadedPaths, string? requestedFileName,
        bool includePassed, int maxResults)
    {
        var results = new List<TrxParseResult>();
        try
        {
            foreach (var path in downloadedPaths)
            {
                var fileInfo = new FileInfo(path);
                if (fileInfo.Length > MaxSearchFileSizeBytes)
                    throw new HelixException($"Test result file '{Path.GetFileName(path)}' exceeds the {MaxSearchFileSizeBytes / (1024 * 1024)}MB size limit.");

                var parsedFileName = requestedFileName ?? Path.GetFileName(path);
                var parsed = TryParseTestFile(path, parsedFileName, includePassed, maxResults);
                if (parsed != null)
                    results.Add(parsed);
            }
        }
        finally
        {
            foreach (var p in downloadedPaths)
                try { File.Delete(p); } catch { }
        }

        return results;
    }

    /// <summary>Parse downloaded XML files best-effort — skip unrecognized/malformed files gracefully.</summary>
    private static List<TrxParseResult> ParseDownloadedFilesBestEffort(
        List<string> downloadedPaths, bool includePassed, int maxResults)
    {
        var results = new List<TrxParseResult>();
        try
        {
            foreach (var path in downloadedPaths)
            {
                var fileInfo = new FileInfo(path);
                if (fileInfo.Length > MaxSearchFileSizeBytes)
                    continue; // Skip oversized files in best-effort mode

                try
                {
                    var parsedFileName = Path.GetFileName(path);
                    var parsed = TryParseTestFile(path, parsedFileName, includePassed, maxResults);
                    if (parsed != null)
                        results.Add(parsed);
                }
                catch (XmlException)
                {
                    // Skip files that aren't valid XML or have security-blocked content
                    continue;
                }
            }
        }
        finally
        {
            foreach (var p in downloadedPaths)
                try { File.Delete(p); } catch { }
        }

        return results;
    }

    /// <summary>Match Helix names using case-insensitive globs or, without wildcards, substrings.</summary>
    public static bool MatchesPattern(string name, string pattern) =>
        pattern.Length == 0 || HlxNameGlob.IsMatch(name, pattern);
}
