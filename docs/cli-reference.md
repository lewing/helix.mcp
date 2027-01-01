# hlx CLI Reference

`hlx` is the standalone CLI for [helix.mcp](../README.md) — it works without any MCP server or configuration. It provides direct access to Helix and Azure DevOps CI data from the terminal.

> **Investigation path:** use `hlx test-results` only when the work item uploads structured results to Helix; otherwise pivot to `hlx azdo test-runs` + `hlx azdo test-results`, or `hlx search-log` when the useful signal is only in console output. In MCP mode, `helix_ci_guide(repo)` is the repo-specific entry point when that choice varies by repo.

## Installation

```bash
# Install as a global tool
dotnet tool install -g lewing.helix.mcp

# Or run without installing (requires .NET 10)
dnx lewing.helix.mcp <command>
```

After installation, the `hlx` command is available globally.

> When running from a local build, substitute `dotnet run --project src/HelixTool --` for `hlx`.

## Authentication

### Helix

```bash
hlx login              # Opens browser to token page, stores via git credential
hlx login --no-browser # Skip browser (SSH sessions)
hlx auth-status        # Check current auth status
hlx logout             # Remove stored token
```

Or set `HELIX_ACCESS_TOKEN` environment variable for CI/CD.

### Azure DevOps

Set `AZDO_TOKEN` environment variable, or sign in via Azure CLI (`az login`). Public projects work without auth.

## Helix Commands

### `hlx status <jobId> [failed|passed|all]`

Show work item pass/fail summary for a Helix job. Filter is a positional arg (default: `failed`).

```bash
hlx status 02d8bd09-9400-4e86-8d2b-7a6ca21c5009
hlx status 02d8bd09 all
```

Accepts bare GUIDs, short prefixes, or full Helix URLs:

```bash
hlx status https://helix.dot.net/api/jobs/02d8bd09-9400-4e86-8d2b-7a6ca21c5009/details
```

### `hlx logs <jobId> <workItem>`

Download console log to a temp file and print the path. The saved file is the original log, byte-for-byte, so any signed URLs in it are not redacted; MCP `helix_logs`, which returns log text, shows SAS signatures as `sig=REDACTED`.

```bash
hlx logs 02d8bd09 "dotnet-watch.Tests.dll.1"
```

### `hlx files <jobId> <workItem>`

List uploaded files for a work item, grouped by type (binlogs, test results, other).

```bash
hlx files 02d8bd09 "dotnet-watch.Tests.dll.1"
```

### `hlx download <jobId> <workItem> [--pattern PAT]` or `hlx download --url <url>`

Download work item files to a temp directory, or download a file by direct blob storage URL. `--url` (and MCP `helix_download`) only accepts `https` URLs on `helix.dot.net` and `*.blob.core.windows.net`; redirects are followed manually (at most 5) with each hop validated. Helix file URLs printed in output are redacted to a validated SAS allowlist:

- **Kept** (values that fail validation are dropped): `sv` (`yyyy-MM-dd`), `st`/`se` (ISO-8601 UTC date or date-time), `sr` (`b`, `bs`, `bv`, `c`, `d`, `f`, `s`), `sp` (1–16 distinct characters from known Azure SAS permissions, in a recognized service/account permission order), `spr` (`https` or `https,http`), `ss` (1–4 of `b`/`f`/`q`/`t`), `srt` (1–3 of `s`/`c`/`o`). `sp` uses a fixed set of service/account permission orderings; this is not full resource-specific SAS validation.
- **`sig`** is replaced with `sig=REDACTED`; every other parameter is removed. If anything was removed, `&REDACTED` is appended; if no field is kept, the query is just `?REDACTED`.
- Keys are matched case-sensitively after URL-decoding, kept values are re-encoded, and userinfo and fragments are stripped.

`--pattern` matches file names case-insensitively, including any uploaded directory prefix.
Use `*` for zero or more characters or `?` for one character; a pattern without either
wildcard is a substring match. If no files match, the command exits `1` and prints `[]`
to stdout in JSON mode or a diagnostic to stderr in text mode.

```text
in:  https://helix.blob.core.windows.net/logs/console.log?sv=2021-08-06&se=2026-12-01T00%3A00%3A00Z&sr=b&sp=r&skoid=abc&sig=AbC%2B123
out: https://helix.blob.core.windows.net/logs/console.log?sv=2021-08-06&se=2026-12-01T00%3A00%3A00Z&sr=b&sp=r&sig=REDACTED&REDACTED
```

```bash
hlx download 02d8bd09 "dotnet-watch.Tests.dll.1" --pattern "*.binlog"
hlx download --url "https://helix.dot.net/..."
```

### `hlx find-files <jobId> [--pattern PAT] [--max-items N]`

Search across work items using the same file-name patterns as `hlx download`.

```bash
hlx find-files 02d8bd09 --pattern "*.binlog"
hlx find-files 02d8bd09 --pattern "*.dmp" --max-items 10
```

### `hlx work-item <jobId> <workItem>`

Detailed work item info: exit code, state, machine, duration, failure category, uploaded files.

```bash
hlx work-item 02d8bd09 "dotnet-watch.Tests.dll.1"
```

### `hlx batch-status <jobId1> <jobId2> ...`

Status for multiple jobs in parallel with aggregate totals.

```bash
hlx batch-status 02d8bd09 a1b2c3d4 e5f6a7b8
```

### `hlx search-log <jobId> <workItem> <pattern> [--file-name NAME] [--context N] [--max-matches N]`

Search a work item's console log or an uploaded file for lines matching a pattern. SAS signatures in returned lines are shown as `sig=REDACTED` (the rest of each URL is unchanged); redaction happens before matching.

```bash
hlx search-log 02d8bd09 "dotnet-watch.Tests.dll.1" "error CS"
hlx search-log 02d8bd09 "dotnet-watch.Tests.dll.1" "FAIL" --file-name "testhost.log" --context 5 --max-matches 20
```

### `hlx test-results <jobId> <workItem> [--file-name NAME] [--include-passed] [--max-results N]`

Parse Helix-hosted structured test result files and display structured results.

```bash
hlx test-results 02d8bd09 "dotnet-watch.Tests.dll.1"
hlx test-results 02d8bd09 "dotnet-watch.Tests.dll.1" --include-passed
```

## AzDO Commands

### `hlx azdo build <buildId>`

Get details of a specific Azure DevOps build.

```bash
hlx azdo build 12345678
hlx azdo build "https://dev.azure.com/dnceng-public/public/_build/results?buildId=12345678"
```

### `hlx azdo builds [options]`

Discover builds; defaults remain `dnceng-public/public`, full fields and top=20.

```bash
hlx azdo builds --branch main --json
hlx azdo builds --definition-name '*wasm*' --result failed --projection compact --json
hlx azdo builds --pr-number 12345 --repository-id dotnet/runtime --repository-type GitHub --all --output builds.json
```

| Flags | Meaning |
|---|---|
| `--org`, `--project` | AzDO source context; retained in continuation and full build URLs. |
| `--branch`, `--pr-number` | Mutually exclusive; short branches normalize to `refs/heads/` without changing case. PR candidates use `refs/pull/N/merge` and validate returned PR metadata. A PR number alone is not repository-global identity. |
| `--definition-id`, `--definition-name` | Mutually exclusive. Names use exact equality unless `*`/`?` appears; duplicate exact names form a union with IDs/paths, zero matches is complete empty. |
| `--build-number` | Exact/prefix provider search; other globs are applied locally before logical paging. |
| `--tags <csv>` | Required tags, AND semantics, case preserved. MCP/JSON query arrays can represent a literal comma inside one tag; such predicates are applied locally. |
| `--result` | `none`, `succeeded`, `partiallySucceeded`, `failed`, `canceled`. |
| `--reason` | One provider reason: `none`, `manual`, `individualCI`, `batchedCI`, `schedule`, `scheduleForced`, `userCreated`, `validateShelveset`, `checkInShelveset`, `pullRequest`, `buildCompletion`, `resourceTrigger`, `triggered`, `all`. |
| `--repository-id`, `--repository-type` | Provider identity and type, e.g. `dotnet/runtime`, `GitHub`; not an assumed repository display name. |
| `--status`, `--min-time`, `--max-time`, `--query-order` | Bounds use the requested queue/start/finish time field. Default order is `queueTimeDescending`; no automatic finish-time rewrite. Recognized provider status/order incompatibility keeps order/time and applies status locally. Nonterminal status plus finish-time order is invalid. |
| `--projection full\|compact` | Full preserves provider fields; compact returns IDs, build number/status/result/reason, definition, branch/times, repository and full `webUrl`. |
| `--top`, `--limit`, `--offset`, `--view-id` | Positive output counts and nonnegative logical offsets. Conflicting explicit aliases are invalid; `viewId` refuses shifted live membership. No collection-derived access maximum. |
| `--all`, `--delivery auto\|inline\|file\|chunked`, `--output <path>` | `--all` requests the entire selected scope; without it only the requested window (default 20) is selected. `--delivery`/`--output` choose streamed stdout, an output file or a verified private evidence reference and do not widen the window by themselves. `hlx_read_evidence` reads references in advancing bounded chunks. Output must be outside an active read-only snapshot. |
| `--json`, `--raw-json`, `--allow-truncated`, `--allow-large` | JSON includes list/source/query/definition/cache/continuation metadata; raw JSON is the bare row array (`--all --projection full --raw-json` preserves the old full-array representation). `--allow-truncated` changes only partial-list exit status. Interactive queries need no `--allow-large` unlock. |

`total` is exact only after source exhaustion; provider wrapper `count` is not a global total.
A nonzero final page remains `complete=false`, even when `next=null`; use its full-access
recovery action. Inline partial lists exit 2; explicit `--output`/`--delivery file|chunked`
writes exit 0 whether or not the selection is complete, so pass `--all` for the complete set.
MCP adds `maxResponseBytes` (default 12,288) as a shaping target, never a data-size denial.
Large full representations become verified files, not stripped fields or oversized inline JSON.
Live browsing freshness is 30 seconds; frozen collection evidence has longer physical retention.

### `hlx azdo timeline <buildId> [options]`

```
hlx azdo timeline <buildId> [--filter failed|all|running|pending|incomplete|issues]
    [--record-id ID] [--parent-id ID] [--type Stage|Phase|Job|Task|Checkpoint]
    [--result R] [--state pending|inProgress|completed] [--name GLOB]
    [--expand none|ancestors|children|descendants|ancestorsAndChildren|ancestorsAndDescendants]
    [--projection triage|compact|full|summary] [--include-phase]
    [--preview-issue-limit N] [--preview-chars N]
    [--offset N] [--limit N] [--view-id ID]
    [--issue-offset N] [--issue-limit N]
    [--all] [--delivery auto|inline|file|chunked] [--output PATH] [--allow-truncated]
    [--json] [--raw-json]
```

Triage an AzDO build timeline: errors/Helix-first Jobs/Tasks, short deduplicated issue
previews (with counts), and log IDs. **Default view** (`--projection triage`, the default):
at most 10 rows, ancestors included, Phase rows omitted, up to 5 deduplicated issue
previews per row (200 Unicode scalars each). `--filter` defaults to `failed` (non-succeeded
records or any timeline issue) for ordinary triage; it resolves to `all` once an explicit
`--record-id`/`--parent-id`/`--type`/`--result`/`--state`/`--name` selector is supplied with
no `--filter` given, so a deliberate exact lookup is not implicitly narrowed to failures.
`--projection compact` returns identity/count rows without preview text; `--projection full`
returns original record detail (including Phase by default); `--projection summary` returns
aggregate counts only, no records. SAS signatures in issue text (such as Helix monitor
`Console:` URLs) are shown as `sig=REDACTED`, including in `--raw-json`, `--output`, and
file/evidence deliveries.

Paging uses `--offset`/`--limit` (default 10 rows) plus a server-reported `viewId` — pass the
prior response's `viewId` back on the next page so a changed/stale source is rejected instead
of silently shifting pages. The JSON envelope's `next` field (`{ offset, limit, viewId }` or
`null` on the final page) is only the bare page coordinates for the next call, not a complete
re-invocation — it omits the filter/selector/projection settings of the current request. Where
present, a row/action's `continuation` field (`{ tool, arguments }`) is the exact full
`azdo_timeline` invocation, preserving every selector and setting, and is what to use to
reliably resume or reproduce the current view.
Preview settings are part of `viewId`: continuations preserve them even when a later row
exceeds the inline budget, delivering that page as evidence instead of changing the view.
Authenticated `hlx_read_evidence` follow-ups resolve the same credential identity as acquisition,
including the source/display-token fallback when no explicit cache identity is available.

`--all` requests the complete selected scope, ignoring the row-count/byte-shaping target, and
retrieves the complete selection — the same as the MCP `delivery="file"` path it corresponds
to. `--delivery auto|inline|file|chunked` (default `auto`) mirrors the MCP `delivery` parameter:
`auto` keeps a useful inline page; `file`/`chunked` retrieve the complete selection and deliver
it via `--output` or a verified evidence reference readable with `hlx_read_evidence`. There is no
`--delivery all` value — combine `--all` with `--delivery file` (or just `--all`, which already
implies complete-scope file/evidence delivery) to force a complete selection. `--output PATH`
writes the complete requested selection as JSON to a file and prints a small receipt (`sha256`,
byte count, path) instead of inlining it. If `--output` resolves inside an active read-only eval
snapshot (`HLX_EVAL_SNAPSHOT`), the write is refused with an exact, directly-executable recovery
command to retry outside the snapshot.

`--json` prints the `.results[]`-keyed JSON envelope used by other CLI list commands (`ok`,
`results`, `returned`, `complete`, `next`, `viewId`, `cache`, ...) and exits **2** when the
printed page is incomplete and `--allow-truncated` was not passed (0 on a complete page).
This is an intentional breaking change from the legacy `{id, records}` shape — see
[CHANGELOG.md](../CHANGELOG.md). `--raw-json` preserves that legacy `{id, records}` shape with
full Phase/issue detail and the original `failed`/`all` filter semantics only; it ignores the new
selectors (`--record-id`, `--parent-id`, `--type`, `--result`, `--state`, `--name`, `--expand`,
`--projection`), so it is not a substitute for an exact-lookup request — it is the escape path for
offline snapshot replay and always exits 0. Offline replay (`HLX_EVAL_SNAPSHOT`) works for every
projection (triage/compact/full/summary), not only `--raw-json`.

```bash
hlx azdo timeline 12345678
hlx azdo timeline 12345678 --filter all
hlx azdo timeline 12345678 --projection summary --json
hlx azdo timeline 12345678 --filter all --type Job --result failed --json
hlx azdo timeline 12345678 --record-id <guid> --projection full
```

### `hlx azdo log <buildId> <logId> [--tail-lines N] [--full]`

Get log content for a build log entry. Use log IDs from `timeline` output. Default tail: 500 lines; `--full` fetches the complete log. SAS signatures in the printed text are shown as `sig=REDACTED` (the rest of each URL is unchanged); the cached log is stored as fetched.

```bash
hlx azdo log 12345678 42
hlx azdo log 12345678 42 --tail-lines 100
hlx azdo log 12345678 42 --full
```

### Paging and complete collection

The AzDO list commands `changes`, `test-runs`, `test-results`, `artifacts`, and `test-attachments` support deterministic paging for scanners and offline snapshot population.

AzDO continuation-token list paging follows at most 1000 pages per list request and fails closed with `invalid_response` if the provider repeats a continuation token/request URL or exceeds that cap; partial results are not returned as complete.

**Flags:**

- `--limit N` — Maximum rows to return for this page. Defaults are command-specific: `changes` 20, `test-runs` 50, `test-results` 200, `artifacts` 100, and `test-attachments` 100.
- `--top N` — Compatibility alias for `--limit` on commands that previously accepted `--top`; specify only one of `--limit` or `--top`.
- `--offset N` — Zero-based offset into the complete selected list. Default: `0`.
- `--all` — Return the complete selected list and write/read the complete-list cache key. Mutually exclusive with `--offset`, `--limit`, and `--top`.
- `--allow-truncated` — Keep exit code `0` when a bounded page is truncated. Without it, truncated output exits `2` after writing the usable JSON/human output.

**JSON envelope:**

With `--json`, these commands emit:

```json
{
  "ok": true,
  "results": [],
  "returned": 0,
  "total": 0,
  "offset": 0,
  "limit": 100,
  "complete": true,
  "truncated": false,
  "next": null,
  "cache": {
    "key": "azdo:...",
    "completeKey": "azdo:..."
  },
  "note": null
}
```

Envelope fields:

- `ok` — `true` for successful list output. Hard acquisition failures use the error envelope described in [Errors and exit codes](#errors-and-exit-codes).
- `results[]` — The returned page or complete selected list. Scripts migrating from the old JSON array shape should read `.results`.
- `returned` — Number of rows in `results[]`.
- `total` — Total rows in the complete selected list before paging.
- `offset` — Zero-based offset represented by this response (`0` for `--all`).
- `limit` — Requested page size, or `null` for `--all`.
- `complete` — `true` when this response contains the complete selected list.
- `truncated` — `true` when this response is a bounded page rather than the complete selected list.
- `next` — `{ "offset": N, "limit": N }` when another page exists after this response; otherwise `null`.
- `cache.key` — Backing cache key used to serve/replay this list response. List envelopes currently use the complete selected-list cache key here.
- `cache.completeKey` — Cache key for the complete selected list; currently the same value as `cache.key`. In eval mode, capped MCP/list calls can be served from this complete key.
- `note` — Human-readable truncation guidance, present only when `truncated` is `true`.

Exit codes for these list commands:

| Code | Meaning |
|------|---------|
| `0` | The response is complete, or `--allow-truncated` was supplied. |
| `2` | A bounded response was written with `truncated == true` and `--allow-truncated` was not supplied. Fetch `next`, rerun with `--all`, or opt into legacy success semantics with `--allow-truncated`. |
| `1` | Invalid arguments or hard acquisition/command failure. |

Example generated from a live public AzDO run:

```bash
cd src/HelixTool
DOTNET_ROLL_FORWARD=Major dotnet run -- azdo test-runs 1621192 --limit 1 --json
echo exit=$?
```

```json
{
  "ok": true,
  "results": [
    {
      "id": 44915306,
      "name": "build_linux_x64_checked_CLR_R2R_Tests_ios_arm64-xunit",
      "state": "Completed",
      "totalTests": 49,
      "passedTests": 36,
      "unanalyzedTests": 0,
      "failedTests": 0,
      "incompleteTests": 0,
      "notApplicableTests": 13,
      "startedDate": null,
      "completedDate": null,
      "buildConfiguration": null
    }
  ],
  "returned": 1,
  "total": 49,
  "offset": 0,
  "limit": 1,
  "complete": false,
  "truncated": true,
  "next": {
    "offset": 1,
    "limit": 1
  },
  "cache": {
    "key": "azdo:7af1ee30:dnceng-public:public:testruns:v3:1621192:window:0:1",
    "completeKey": "azdo:7af1ee30:dnceng-public:public:testruns:v3:1621192:all"
  },
  "note": "Showing 1 of 49 from azdo test-runs. Re-run with --all or --offset 1 --limit 1."
}
exit=2
```

### `hlx azdo changes <buildId> [--limit N|--top N] [--offset N] [--all] [--allow-truncated]`

List commits/changes associated with a build. Default limit: 20.

```bash
hlx azdo changes 12345678
hlx azdo changes 12345678 --all
```

### `hlx azdo test-runs <buildId> [--limit N|--top N] [--offset N] [--all] [--allow-truncated]`

List test runs for a build (total, passed, failed counts). Default limit: 50.

```bash
hlx azdo test-runs 12345678
hlx azdo test-runs 12345678 --limit 100 --offset 100
```

### `hlx azdo test-results <buildId> <runId> [--limit N|--top N] [--offset N] [--all] [--allow-truncated] [--outcomes OUTCOMES]`

Get test results for a specific test run. Defaults to failed tests (top 200).

```bash
hlx azdo test-results 12345678 98765
hlx azdo test-results 12345678 98765 --all
hlx azdo test-results 12345678 98765 --outcomes "Passed,Failed"
hlx azdo test-results 12345678 98765 --outcomes NotExecuted
```

`--outcomes` accepts a comma-separated list of AzDO test outcome names (e.g. `Failed`, `Passed`, `NotExecuted`). Default: `Failed`.

### `hlx azdo artifacts <buildId> [--pattern PAT] [--limit N|--top N] [--offset N] [--all] [--allow-truncated]`

List build artifacts. Supports glob-style filtering. Default limit: 100 after `--pattern` filtering.

```bash
hlx azdo artifacts 12345678
hlx azdo artifacts 12345678 --pattern "*.binlog"
hlx azdo artifacts 12345678 --pattern "Logs_Build_*" --all
```

### `hlx azdo search-log <buildId> [--log-id N] [--pattern P] [--context-lines N] [--max-matches N] [--max-logs N] [--min-lines N]`

Search a specific build log, or omit `--log-id` to search ranked build log steps across the build. SAS signatures in returned lines are shown as `sig=REDACTED`; redaction happens before matching.

```bash
hlx azdo search-log 12345678 --log-id 42 --pattern "error CS"
hlx azdo search-log 12345678 --pattern "FAIL" --max-matches 30
```

### `hlx azdo search-timeline <buildId> <pattern> [--type Stage|Job|Task] [--result failed|all]`

Search timeline records by name or issue pattern. SAS signatures in issue text are shown as `sig=REDACTED`; redaction happens before matching.

```bash
hlx azdo search-timeline 12345678 "test"
hlx azdo search-timeline 12345678 "build" --type Task --result all
```

### `hlx azdo evidence plan <buildId> [--job-results RESULTS] [--artifact-pattern PAT] [--artifact-job-prefix PREFIX] [--keep-attempt-prefix] [--match MODE] [--helix-failure-offset N] [--helix-failure-limit N] [--json]`

Plan failed/canceled job → artifact evidence mapping. Returns a bounded plan with candidate artifacts (if any) for each selected job, ranked by attempt number. It never silently chooses: ambiguous matches retain ranked candidates and report the full candidate count. If the build contains arcade queue-monitor jobs, also parses Helix work-item failures from timeline issues into deterministic `helixFailures[]` rows suitable for fetching with Helix tools.

```bash
# Map failed and canceled jobs to evidence artifacts
hlx azdo evidence plan 12345678

# Map only failed jobs using the default auto strategy (source ID, then name fallback)
hlx azdo evidence plan 12345678 --job-results failed

# Map to artifacts matching a specific prefix, using normalized-exact matching.
# AttemptN_ is stripped by default.
hlx azdo evidence plan 12345678 --artifact-pattern "Logs_Build_*" --artifact-job-prefix "Logs_Build_" --match normalized-exact

# Keep the literal AttemptN_ segment (this is a bare presence flag)
hlx azdo evidence plan 12345678 --keep-attempt-prefix

# Page through Helix monitor failures (when present)
hlx azdo evidence plan 12345678 --helix-failure-limit 50 --helix-failure-offset 0

# Output as JSON
hlx azdo evidence plan 12345678 --json
```

**Parameters:**

- `--job-results RESULTS` — Comma-separated timeline result filter. Default: `failed,canceled`. Allowed: `failed`, `canceled`, `abandoned`, `skipped`, `succeededWithIssues`, `succeeded`, `none`. Case-insensitive. All other values yield an error listing the valid options.

- `--artifact-pattern PAT` — Glob pattern to filter artifacts (e.g., `Logs_Build_*`, `*.binlog`). Default: no filter (all artifacts considered).

- `--artifact-job-prefix PREFIX` — Prefix to strip from artifact names before matching to job names (e.g., `Logs_Build_`). Default: no prefix stripping.

- `--keep-attempt-prefix` — Bare presence flag (it takes no value). Keep `Attempt{N}_` in artifact names after removing `--artifact-job-prefix`. By default this segment is stripped (e.g., `Logs_Build_Attempt1_JobName` → `JobName`), parsed into each candidate's `attempt`, and used for ranking. With this flag, the segment remains part of the name used by name-based matching and the candidate `attempt` property is omitted. The flag is omitted by default.

The MCP equivalent keeps its positive `stripAttemptPrefix` boolean, which defaults to `true`. Thus CLI `--keep-attempt-prefix` is equivalent to MCP `stripAttemptPrefix: false`; omitting either option preserves strip-by-default behavior.

- `--match MODE` — Matching strategy. Default: `auto`.
  - `auto` — Join by artifact `source` (GUID) first, fall back to normalized-exact name matching. **Recommended.** Handles retried jobs correctly and has 0% miss rate on real builds.
  - `source-id` — GUID join only; unmapped jobs reported as `missing`. No fallback.
  - `normalized-exact` — Name-only matching (dotnet/runtime PR #132609 parity). Note: 12.7% miss rate on real builds with matrix variants, and 100% ambiguous on retried jobs. Kept for reproduction/audit purposes.
  - `exact` — Ordinal-ignore-case equality after prefix stripping, with no normalization.

- `--helix-failure-offset N` — Offset into parsed Helix monitor failures (for deterministic collectors). Default: `0`. Used with `--helix-failure-limit` to page through `helixFailures[]` when the total exceeds the limit.

- `--helix-failure-limit N` — Maximum parsed Helix monitor failures to return. Default: `200`, max: `1000`. Any page where `helixFailureTotal > helixFailures.length` is a partial response: `complete` is `false`, `truncated` is `true`, `helixFailuresTruncated` is `true`, `incompleteDetails[].code` includes `helix_failures_truncated`, and the CLI exits `2`. This fail-closed rule also applies to later offset pages, including a final page such as `showing 3-3 of 3`, because that single response does not contain every parsed failure. Collectors should treat exit `2` from Helix-failure paging as "fetch/merge remaining pages" or request a `--helix-failure-limit` greater than or equal to `helixFailureTotal` when they need a single complete response. Helix failures are parsed from timeline issues in arcade queue-monitor jobs; returned only when the monitor job is selected by `--job-results` and its timeline issues contain parseable work-item failures. A monitor job with unparseable failures, unresolved Helix job IDs, or partial paging remains incomplete with explicit `incompleteDetails[].code` reasons.

**Exit Codes:**

| Code | Meaning |
|------|---------|
| `0` | Plan produced and `complete == true`: selected artifact jobs are mapped, monitor failures (if any) are parseable, and no evidence-plan output was truncated. A paged response is complete only when the page itself contains all parsed Helix failures. |
| `2` | Plan produced but `complete == false` because of ambiguous/missing artifacts, truncation, partial Helix-failure paging, unparseable monitor output, or unresolved monitor Helix job IDs. **The bounded plan is still written to stdout.** For paging collectors, treat this as a signal to continue fetching/merging pages or retry with a limit at least as large as `helixFailureTotal`. |
| `1` | Hard error: invalid argument, build not found, timeline unavailable, or network error. |

**Output Structure (JSON):**

Without `--json`, the CLI prints a deterministic human-readable plan. With `--json`, it emits the pretty-printed structured response below; MCP always returns this structure.

- `buildId` — The AzDO build ID (numeric).
- `build` — Build provenance: `buildId`, `buildNumber`, `definitionName`, `definitionId`, `status`, `result`, `sourceBranch`, `sourceVersion`, `finishTime`, `webUrl`, `org`, `project`. PR metadata (if applicable): `prNumber`, `prSourceSha`, `prSourceBranch`, `prIsFork`, `prDraft`, `prProviderId`.
- `buildIncomplete` — `true` if the AzDO build is still running (status not `"completed"`).
- `matchStrategy` — Canonical lowercase form of the effective `--match` value (e.g., `"auto"`, `"source-id"`). Mixed-case input is accepted and emitted in lowercase.
- `jobResultsFilter` — The `--job-results` values that were matched.
- `artifactPattern`, `artifactJobPrefix`, `stripAttemptPrefix` — Echo of the effective input options. `stripAttemptPrefix` is `false` when the CLI receives `--keep-attempt-prefix`.
- `entries[]` — One entry per selected job. Each contains:
  - `jobId`, `jobName` — Timeline record GUID and display name.
  - `jobResult` — The job's result value (e.g., `"failed"`, `"canceled"`).
  - `jobOrder` — Timeline record order (if present).
  - `jobAttempt` — Job attempt number from the timeline (if present).
  - `matchedBy` — Which strategy produced this entry's candidates: `"source-id"`, `"normalized-name"` (from `--match normalized-exact`), `"exact"`, or `null` (missing).
  - `status` — `"mapped"` (exactly one candidate), `"ambiguous"` (multiple), or `"missing"` (zero).
  - `candidates[]` — Up to 10 ranked candidate artifacts. Each carries direct fields: `rank` (0-based), `artifactId`, `artifactName`, `source` (job GUID that published it), `attempt` (parsed from `AttemptN_` when attempt-prefix stripping is enabled, as it is by default; omitted with `--keep-attempt-prefix`), `resourceType`, `downloadUrl`, and `sizeBytes`.
  - `candidateTotal` — Total matching candidates before the returned list was bounded.
  - `candidatesTruncated` — `true` when `candidateTotal` exceeds the number returned in `candidates`.
  - `candidateNote` — Human-readable candidate truncation summary, present when `candidatesTruncated` is `true`.
- `helixFailures[]` — Parsed Helix work-item failures from arcade queue-monitor timeline issues (returned only when a monitor job is selected by `--job-results` and parseable failures are found). **Not artifacts.** Each contains:
  - `monitorJobId`, `monitorJobName` — The AzDO queue-monitor job GUID and name that published the failures.
  - `monitorJobResult` — The monitor job's result (e.g., `"failed"`, `"canceled"`).
  - `monitorJobOrder`, `monitorJobAttempt` — Timeline record order and attempt (if present).
  - `monitorTaskId`, `monitorTaskName` — AzDO task GUID and name that ran the monitor (if available).
  - `helixJobId` — Helix job ID (used by the suggested Helix fetch tools).
  - `helixJobName` — Helix job display name (if parsed).
  - `leg`, `queue` — Helix job leg and queue names (if parsed).
  - `workItem` — Helix work-item name (used with `helixJobId` by work-item-scoped fetches).
  - `state` — Work-item state (e.g., `"Finished"`, `"Active"`).
  - `exitCode` — Work-item exit code (if available).
  - `details` — Work-item failure details or error message as reported by the monitor, with SAS signatures (for example in its `Console:` URL) shown as `sig=REDACTED`. Fetch the log with `helixJobId` + `workItem` (see `suggestedFetches`) rather than that URL.
  - `sourceFormat` — Parsing source: `"legacy"` (dotnet arcade v5 format), `"monitor-warning"`, or `"monitor-tree"`.
  - `suggestedFetches[]` — Deterministic drilldown fetch intents for scripts. Each contains:
    - `tool` — MCP/CLI tool name. Emitted values are `"helix_work_item"`, `"helix_logs"`, and `"helix_files"`.
    - `helixJobId` — Job ID to pass to the tool.
    - `workItem` — Work-item name (if applicable for this fetch).
    - `purpose` — Human-readable description of why this fetch is suggested.
- `helixFailureOffset`, `helixFailureLimit` — Echo of paging parameters from `--helix-failure-offset` / `--helix-failure-limit`.
- `helixFailureTotal` — Total parsed Helix monitor failures before paging bounds were applied.
- `helixFailuresTruncated` — `true` when `helixFailureTotal > helixFailures.length`. This marks the current response as a partial page even if the offset is on the last row range; it does not necessarily mean another page exists after the current offset.
- `incompleteDetails[]` — Machine-readable completeness diagnostics (present only if `complete == false`). Each contains:
  - `code` — Stable machine-readable reason:
    - `"artifact_ambiguous"` — A selected artifact job matched multiple candidate artifacts, so none was selected.
    - `"artifact_missing"` — A selected artifact job had no matching artifact candidate.
    - `"candidates_truncated"` — A job's candidate artifact list exceeded the per-entry bound and was truncated.
    - `"entries_truncated"` — Selected artifact jobs exceeded the plan entry bound, so some jobs are not represented.
    - `"helix_failures_truncated"` — Parsed Helix monitor failures exceeded the count returned in the current `--helix-failure-offset`/`--helix-failure-limit` page.
    - `"monitor_unparseable"` — A selected Helix-monitor-like job failed but timeline issues contained no parseable Helix work-item failures.
    - `"monitor_unresolved_job_id"` — Failure-shaped monitor timeline entries were found, but their Helix job ID could not be recovered.
  - `message` — Human-readable explanation.
  - `jobId`, `jobName` — Associated job GUID and name (present for job-specific issues).
  - `count`, `total` — When applicable (e.g., for truncation): count returned, total available.
- `complete` — `true` only when selected artifact jobs are complete (`status == "mapped"`) and `incompleteDetails[]` is empty (no monitor parse/unresolved/truncation diagnostics and no partial Helix-failure page).
- `incompleteReasons[]` — Human-readable lines (present only if `complete == false`) explaining ambiguities, gaps, entry truncation, partial Helix-failure pages, or monitor parsing issues. Human output prints `incompleteDetails[]` as bracketed stable codes, e.g. `- [monitor_unparseable] ...`. Helix paging messages use explicit ranges such as `Helix monitor failures truncated: showing 1-1 of 2.`
- `warnings[]` — Non-fatal planning diagnostics in deterministic order, capped at 10. Always present (empty when there are no warnings).
- `warningTotal` — Total warnings before the 10-item bound. Always present.
- `warningsTruncated` — `true` when `warningTotal` exceeds the number returned in `warnings`; otherwise `false`. Always present.
- `truncated` — `true` if either the 200-entry limit, any entry's 10-candidate limit, or the current Helix failure page is partial (`helixFailureTotal > helixFailures.length`).
- `totalEntries` — Total selected artifact jobs (present when artifact entry/candidate planning was truncated; omitted for Helix-only truncation).
- `note` — Present on truncation; summarizes entry truncation, candidate-list truncation, or Helix failure truncation.
- `generatedAt` — ISO 8601 timestamp when the plan was generated.

**Why `auto` is the default:** Testing on real AzDO builds reveals:
- Normalized-name matching (PR #132609) has a **12.7% miss rate** because the AzDO job display name includes a matrix-leg suffix that the artifact omits (for example, job `linux-arm64 release CrossAOT_Mono crossaot` versus artifact `Logs_Build_Attempt1_linux__arm64_release_CrossAOT_Mono`).
- On retried builds, name matching becomes **100% ambiguous** with the default attempt-prefix stripping — both `Attempt1` and `Attempt2` artifacts collapse to the same key and are both returned.
- GUID joining (`artifact.source == job.id`) has a **100% resolution rate** across real builds and correctly handles retries by construction — each artifact carries the exact job GUID that published it.

Use `--match normalized-exact` only if you need to reproduce or audit against the workflow's existing algorithm.

**Example: Full-stack usage**

```bash
BUILD_ID=12345678

# Create a redaction-safe manifest of stable artifact identifiers.
# This projection intentionally does not echo candidate download URLs.
hlx azdo evidence plan "$BUILD_ID" --job-results failed --json | \
  jq '{complete, truncated, artifacts: [.entries[] | select(.status == "mapped") | {jobId, jobName, artifactId: .candidates[0].artifactId, artifactName: .candidates[0].artifactName, source: .candidates[0].source, attempt: .candidates[0].attempt}]}'

# Find ambiguous mappings (manual resolution needed)
hlx azdo evidence plan "$BUILD_ID" --json | \
  jq '.entries[] | select(.status == "ambiguous")'

# Validate completeness before fetching
hlx azdo evidence plan "$BUILD_ID" --json | jq '.complete'

# Convert parsed Helix failures into suggested Helix fetch commands for a script
hlx azdo evidence plan "$BUILD_ID" --json | \
  jq -r '.helixFailures[] | .suggestedFetches[] | "\(.tool) \(.helixJobId) \(.workItem // "")  # \(.purpose)"' | \
  while read cmd; do echo "# $cmd"; done

# Paging collectors: exit 2 means the response is bounded but usable.
# Merge pages until the collected row count reaches helixFailureTotal,
# or rerun once with --helix-failure-limit >= helixFailureTotal.
hlx azdo evidence plan "$BUILD_ID" --helix-failure-limit 1 --json > page.json
status=$?
if [ "$status" -eq 2 ]; then
  jq '{helixFailureOffset, returned: (.helixFailures | length), helixFailureTotal, incompleteDetails}' page.json
fi
```

### `hlx azdo test-attachments <runId> [resultId] [--org ORG] [--project PROJ] [--limit N|--top N] [--offset N] [--all] [--allow-truncated]`

List attachment metadata for a test result (screenshots, logs, dumps), or omit
`resultId` for run-level attachments. Defaults: `--org dnceng-public --project public --limit 100`.
Use `download-test-attachments` for actual bytes.

```bash
hlx azdo test-attachments 98765 1234
hlx azdo test-attachments 98765 1234 --all
```

## Collect Commands

### `hlx azdo download-artifacts <build-id-or-url> [options]`

Download an exact `--artifact-name NAME`, explicit `--pattern GLOB`, or `--all`.
With no resource selector, return choices and a complete-scope action rather than
silently downloading the entire build.

```bash
hlx azdo download-artifacts 1621192 \
  --artifact-name Logs_Build_Attempt1_browser_wasm_linux_Release_LibraryTestsCoreCLR \
  --member-path Release/Build.binlog --output-dir ./evidence --json
hlx azdo download-artifacts 1621192 --pattern 'Logs_Build_*' \
  --member-pattern '**/Build.binlog' --all --all-members --delivery file --json
hlx azdo download-artifacts 1621192 --artifact-name drop --delivery file --json
```

Exact known members use native file transfer. PipelineArtifact sends
`format=file&subPath=/Release/Build.binlog`; the leading slash matters.
Do not use `format=zip` with a file path: the measured provider returns a
22-byte empty ZIP. Glob selection downloads a seekable private ZIP spool and
persists only selected members plus its full covering catalog. A generated source
ZIP's SHA is transfer provenance, not member cache identity. No member selector
means the requested whole archive.

### `hlx azdo download-test-attachments <run-id> [options]`

Omit `--result-id` for run-level attachments; otherwise select that test result.
Use `--attachment-id ID` or `--pattern GLOB`, mutually exclusive, or `--all`.
Organization/project defaults match attachment listing.

```bash
hlx azdo download-test-attachments 98765 --result-id 1234 \
  --attachment-id 77 --content-kind dump --output-dir ./evidence --json
hlx azdo download-test-attachments 98765 --pattern '*.zip' \
  --member-pattern '**/*.dmp' --all-members --delivery file --json
```

Original attachment bytes/content type are preserved; raw dumps are not renamed
to ZIPs. ZIP selection is explicit, nonrecursive, and available for either scope.

#### Shared download flags and receipts

| Flag | Default / meaning |
|---|---|
| `--member-path PATH` / `--member-pattern GLOB` | Exclusive relative-path selectors; no synthetic artifact-name prefix. `**/` matches zero or more directories; plain `*` does not cross directories. |
| `--member-offset N`, `--member-limit N` | 0 / 10; report windows, not source-access ceilings. Nonzero member offset requires exact-resource scope and its `viewId`. |
| `--offset N`, `--limit N`, `--view-id ID` | 0 / 10 / absent; exact next report coordinates, with observation fingerprints. |
| `--all`, `--all-members` | Request full resource/member reports; full selected acquisition is independent of inline response size. `--all-members` alone never changes an archive/original-attachment request into extraction; supply `--member-path` or `--member-pattern` to select members. |
| `--delivery auto\|inline\|file\|chunked` | `auto`; oversized reports always have a verified full manifest and reader action. |
| `--output-dir DIR`, `--overwrite` | Private server-local delivery by default; optional Windows-safe, resource-qualified copies. Different existing content is not overwritten without consent. |
| `--output PATH` | Save the complete JSON download report, independently of binary `--output-dir`; verified complete file delivery exits 0. |
| `--resume true\|false` | `true`; completed SHA-verified blobs are reused. Corrupt cached blobs/descriptors/catalogs are reacquired in live mode; snapshot integrity failures remain read-only errors. Offline replay uses available verified bytes even with `false`. Incomplete prefixes/checkpoints are not successful cache keys. |
| `--content-kind auto\|logs\|binlog\|dump\|other` | Routing/progress label only, never permission to obtain bytes. |
| `--max-file-bytes`, `--max-archive-bytes` | Optional intentional planning bounds; **no inferred 50/512 MiB limit**. |
| `--max-total-bytes`, `--max-total-stream-bytes` | Optional nonnegative retained/source planning bounds; zero defers nonempty transfers. Collection shares these budgets across all selected scopes without replenishing exhausted allowances. Cached bytes count toward retained totals; discarded and retried source bytes count as transfer. |
| `--allow-large` | Waive logical planning thresholds, not disk/authentication/integrity checks. Recovery preserves resource/member selection and resets observation cursors so the retry can report the new complete observation. |
| `--max-response-bytes N` | 12288; inline shaping target, effective 8192–16384. Full data remains accessible. |
| `--cache-dir DIR` | Choose live cache storage before acquisition. Cannot replace an active read-only eval snapshot. |
| `--json`, `--schema` | Bounded structured receipts / report schema. No unsolicited binary stdout. |

ZIP bodies spool to disk, but member catalogs and full-report serialization still
materialize in memory; inline shaping does not guarantee bounded-memory behavior.
Broad collector test-result/attachment-volume recovery repairs remain follow-up
work; byte collection does not claim full collector-design compliance.

Receipts expose `results`, resource/member windows, `bytes`, `streamedBytes`,
source mode/provenance, paths, SHA-256, errors, cache keys, `delivery`, `next`,
`continuation`, and `recovery`. The full manifest retains every selected outcome.
An inline partial page exits 2; a failed download exits 1. Explicit file/output
delivery exits 0 when the requested transfer/report is complete. Follow the
manifest's outcome/completeness, not just HTTP 200 or a local filename.

Transfers use 64 KiB buffers, private disk spools and actual free-space checks.
Active required artifacts receive a 24-hour cache retention lease rather than
being evicted to enforce the ordinary cache target. Source counters are separate
from retained member bytes. Authentication/unsafe paths/corruption remain errors.
Explicit artifact members and attachments may themselves contain JSON or HTML;
their MIME type or prefix alone never makes a successful file response an error.
Byte descriptors stay available while their blobs are retained, and maintenance
removes both halves together when evicting bytes. Snapshot output guards resolve
symlinked snapshots and ancestor chains before checking containment.

The measured public PipelineArtifact route rejects HTTP Range on both file and
ZIP requests. Current transfers therefore **restart that upstream file** without
Range rather than append unvalidated bytes; already completed files remain
reusable. Local evidence is always seekable. Use CLI on the debugger host or a
shared filesystem for binary delivery; no public download service or auto-upload
is provided. Analyze binlogs/dumps with external tools.

### `hlx evidence read <evidence-id> [options]`

Reads only scoped hlx-owned references, not arbitrary filesystem paths.
`--offset-bytes 0 --length-bytes 2048 --encoding auto|utf8|base64` returns bounded
data with an exact next action. Large requested lengths remain valid and advance
in chunks. Binary `auto` offers its file delivery rather than unsolicited base64.
`--output PATH` copies the **complete** verified backing payload, independently
of inline range selectors. Text-mode reads show SAS signatures as `sig=REDACTED`;
`--encoding base64` and `--output PATH` return the stored bytes unchanged.
`--resume true` reuses identical output;
`--overwrite` authorizes replacement. `--json` and `--schema` are supported.
Use the same `--cache-dir DIR` as the originating CLI download when reading a
reference produced under an explicitly selected live cache root.

### `hlx collect azdo-builds --query <path> [options]`

Collect the membership of a semantic query, then each member's evidence. This is one
collection, one manifest and one export, not nested CLI invocations or child manifests.

```json
{
  "schemaVersion": 1,
  "org": "dnceng-public",
  "project": "public",
  "definitionName": "runtime",
  "prNumber": "12345",
  "repositoryId": "dotnet/runtime",
  "repositoryType": "GitHub",
  "status": "completed",
  "result": null,
  "queryOrder": "queueTimeDescending",
  "minTime": "2026-09-25T00:00:00Z",
  "maxTime": "2026-10-03T00:00:00Z"
}
```

`--query` is a JSON **file path**, not inline JSON, a URL or a query language. It accepts
the semantic filter names/types listed above (tags as a string array and PR number as a
string), including `definitionId`, `branch`, `buildNumber`, `reason`. Unknown properties,
including `top`, `limit`, `projection` and delivery/collection settings, are rejected.

```bash
hlx collect azdo-builds --query build-query.json --build-scope evidence \
  --cache-dir ./build-cache --export ./build-snapshot --json
```

| Flag | Default | Meaning |
|---|---|---|
| `--build-scope evidence\|metadata` | `evidence` | Evidence delegates existing per-build phases; metadata stores membership and complete build metadata only. |
| `--max-builds` | 50 | Unattended member planning threshold; explicit higher counts are honored. |
| `--max-definitions` | 25 | Unattended name-resolution planning threshold, never an interactive definition limit. |
| `--max-scan-builds` | 5000 | Unattended discovery scan threshold; collect-only, not a browsing quota. |
| `--max-set-test-results` | 10000 | Run-wide unattended result planning threshold. Explicit `--test-scope all` streams complete results beyond it. |
| `--max-set-test-attachments` | 1000 | Run-wide unattended attachment-list planning threshold; explicit all-attachment scope is separately honored. |
| `--allow-large` | false | Waive logical unattended thresholds for the original query; real headroom/auth/integrity constraints remain. |
| `--json` | false | Compact report: manifest/snapshot paths, counts, exit code, incomplete codes and recovery. |
| `--json-manifest` | false | Explicitly print the full persisted aggregate manifest. |

All single-build retry/concurrency/cache/export/resume/log/test/attachment/Helix/binary
policy flags are supported. Members run sequentially with the existing resource semaphore
(default six), avoiding a nested concurrency multiplier. Required evidence for the whole
set precedes optional binary transfers; those share retained/source-byte budgets.
Each member's Helix bytes consume the retained-byte allowance once; completed AzDO transfers
remain charged to the set's retained/source-byte budgets even if later metadata acquisition fails.
Provider failures are isolated per build, including during optional transfers: later members
are still collected, and each failed member retains its own attempts and exit code.
An explicit `--max-set-test-attachments` replaces the default per-build attachment allowance
unless `--max-test-attachments` supplies a separate per-build limit.
`--export` without `--cache-dir` uses an isolated `.hlx-collections/<id>` run cache, not the
shared cache. Keep the printed cache and manifest paths for continuation.

Discovery records an omitted upper-time bound as a capture ceiling in `effectiveQuery`,
without changing the replayable caller query. Default deferral saves a discovery checkpoint,
partial manifest and exact original argv plus `--allow-large --resume`, the original cache/
manifest paths and a fresh export destination. Run that returned argv rather than guessing
which numeric cap to increase. Resume preserves the original ceiling/mapping/membership;
changing criteria is a new collection. Progress goes to stderr; cancellation retains work.
Resume reads a capture-specific checkpoint before newer browsing captures and verifies its
capture identity, manifest SHA-256 and backing pages. Refreshing the same query cannot replace
that checkpoint, including when discovery finished but only some members were collected.
A provider failure while resuming discovery is recorded separately and does not delete the
capture; retry the same resume after resolving access or service errors. Successful cached
Helix files are reused using each member's prior attempts instead of downloading again.
Member test-result/attachment deferrals also choose a fresh aggregate export destination;
per-member exports remain disabled.
Build-query and streamed test-result pages (including derived failed results) use
content-addressed identities, so concurrent captures cannot overwrite another index's pages.
Missing or corrupt streamed pages are classified cache acquisition errors, not internal failures.
If only the derived failed-result index was evicted, all-outcome collection rebuilds it from
verified captured pages without fetching the results again; the derived pages/index share
four-hour retention. Artifact byte scope/mode values are case-insensitive in both collection passes.
Covered offline queries that omit an upper-time bound use the source's captured ceiling.
`--resume` requires the original manifest to exist before discovery starts; if it is missing,
omit `--resume` to start a fresh capture.
Missing or mismatched discovery evidence returns `complete=false`, exit 2 and
`discovery_recapture_required` with an exact fresh-capture command. That command omits
`--resume`, keeps the original query/cache, uses a new manifest/export destination and
honors `--allow-large`; it reacquires membership rather than reusing the suspect capture.
To deliberately start over yourself, omit `--resume` and choose a new `--manifest` path.
Policy-excluded phases remain complete; `--allow-incomplete` permits exit 0 for policy-only
deferrals, including build/definition/scan thresholds, without changing `complete=false`.
Acquisition failures (including discovery) exit 2; internal hard
errors remain exit 1 even when other builds finish. Full discovery builds stay cache-backed;
the collection passes retain member IDs, not every full provider object.

Schema-v2 manifests use `kind="hlx.collect.azdo-builds"`, `source.query`, `effectiveQuery`,
`queryHash`, resolved definition IDs/paths, discovery cache/completeness/count/scan/capture/
view metadata, bounded `builds[]` membership rows and flat globally unique attempts. Child
manifests are not nested. Source pages and membership hashes are verified before export.
Existing single-build v1 manifests remain readable/resumable; snapshot SQLite stays schema v2.

Complete `builds:v2:<query-hash>:all` descriptors refer to full-data page keys; output caps,
projection and offsets do not change semantic identity. Definition mappings use
`definitions:v1:<mapping-hash>:all`; partial windows are not complete keys. Legacy 12-hex
build-list keys remain readable using their original hashing contract. An existing collect
manifest can prove a complete source is a superset of a narrower query (result/status/reason,
definition/repository/branch/PR/tags/time). A failed-only set cannot prove all results, another
repository or a different time field. Plain exported caches support exact complete queries,
not unproven cross-query catalog discovery.

Offline `not_in_snapshot` includes the exact same-resource semantic query file/evidence,
**live-mode recollection** argv, new export destination and replay environment/command.
Unset `HLX_EVAL_SNAPSHOT` before collecting; never mutate or recollect into the old snapshot.
`--allow-large` does not create disk space: actual storage failures remain real failures.

### `hlx collect azdo-build <build-id-or-url> [options]`

Collect deterministic evidence for an Azure DevOps build into the normal hlx cache (or an isolated cache root), optionally export that cache as a replayable snapshot, and write a manifest describing every fetch, skip, recorded failure, and gap.

```bash
hlx collect azdo-build 12345678 --export /tmp/build-12345678-snapshot
hlx collect azdo-build "https://dev.azure.com/dnceng-public/public/_build/results?buildId=12345678" --manifest collect.json --json
```

The command cannot run when `HLX_EVAL_SNAPSHOT` is set or when caching is disabled with `HLX_CACHE_MAX_SIZE_MB=0`. It populates live cache entries first; `--export` then copies those entries into a snapshot and copies the manifest to `manifest/hlx-collect-manifest.json` inside the snapshot.

**Flags and defaults:**

| Flag | Default | Meaning |
|------|---------|---------|
| `--cache-dir <dir>` | `null` | Cache base directory to populate. Omit to use the normal hlx cache root, except with `--export`, which uses a fresh isolated per-run temporary cache to avoid exporting other builds or auth partitions. |
| `--manifest <path>` | `null` | Manifest output path. When omitted, writes `hlx-collect-manifest.json` inside the effective cache directory (which includes the auth-partition subdirectory, e.g. `public/`), not CWD. |
| `--resume` | `false` | Reuse successful entries from the previous manifest when the referenced cache evidence still exists. |
| `--export <snapshot-dir>` | `null` | Destination snapshot directory. Must not already exist. |
| `--json` | `false` | Print the complete manifest JSON to stdout after collection. |
| `--allow-incomplete` | `false` | Return exit `0` only when incompleteness is limited to policy-allowed skips. |
| `--max-concurrency <int>` | `6` | Maximum concurrent resource fetches. Must be greater than `0`. |
| `--retry-count <int>` | `3` | Total attempts per transient acquisition. Must be greater than `0`. |
| `--retry-kinds <csv>` | `rate_limited,timeout,transport_error` | Acquisition error kinds retried by the collector. Valid values are `not_found`, `access_denied`, `rate_limited`, `timeout`, `transport_error`, `invalid_response`, and `not_in_snapshot`. |
| `--retry-initial-delay <duration>` | `2s` | Initial retry delay. Accepts `TimeSpan` values or suffixes such as `2s`, `5m`, or `1h`. |
| `--retry-max-delay <duration>` | `30s` | Maximum computed exponential-backoff delay. Accepts the same duration formats as `--retry-initial-delay`; provider `retryAfterSeconds` / `Retry-After` delays are honored separately up to 1 hour. |
| `--artifact-pattern <glob>` | `*` | Artifact-name glob used by evidence planning. |
| `--download-azdo-artifacts <glob>` | absent | Opt-in explicit artifact-byte set; does not silently add a failed-leg or Logs predicate. |
| `--artifact-byte-scope auto\|failed-logs\|selected` | `auto` | Explicit artifact globs use selected scope; otherwise opted-in automatic triage uses failed Logs. `selected` without a name constraint requests all artifacts. |
| `--artifact-byte-mode auto\|members\|archive` | `auto` | Triage uses Build.binlog members. Explicit artifact globs without member selection request original archives. |
| `--download-artifact-members <glob>` | absent | Explicit relative member selection. `**/Build.binlog` is only the automatic triage default. |
| `--download-test-attachments <glob>` | absent | Opt-in filename selection over run/result scope, independent of broad `--test-scope none`. |
| `--download-attachment-members <glob>` | absent | Explicit ZIP members, without automatic nested extraction. |
| `--attachment-content-kind` | `auto` | Progress/routing label only; never a dump-size unlock. |
| `--max-total-stream-bytes` | 2147483648 | Unattended AzDO source-transfer planning target across artifact/attachment families; discarded ZIP bytes count. |
| `--allow-large` | `false` | Waive retained/source planning targets while keeping real storage/integrity/auth protections. |
| `--artifact-job-prefix <prefix>` | `null` | Prefix stripped from artifact names before matching. |
| `--keep-attempt-prefix` | `false` | Keep `AttemptN_` in artifact names instead of stripping it. |
| `--match <mode>` | `auto` | Evidence match strategy: `auto`, `source-id`, `normalized-exact`, or `exact`. |
| `--job-results <csv>` | `failed,canceled` | Timeline job results targeted by evidence planning. Empty CSV falls back to `failed,canceled`. |
| `--log-scope <failed\|all\|none>` | `failed` | `failed` collects logs for failed/non-succeeded timeline records, records with issues, and monitor records referenced by Helix failures; `all` collects every build log; `none` records a policy skip. |
| `--test-scope <failed\|all\|none>` | `failed` | `failed` collects all test-run summaries and failed results; `all` explicitly authorizes every supported AzDO outcome, streamed through cache-backed pages; `none` records a policy skip. Attachment selection is independent. Supported outcomes include `Unspecified,None,Passed,Failed,Inconclusive,Timeout,Aborted,Blocked,NotExecuted,Warning,Error,NotApplicable,Paused,InProgress,NotImpacted`. |
| `--max-test-results <long>` | `10000` (implicit) | Planning/progress threshold, not a gate on explicit `--test-scope all`. Larger source sets stream in bounded pages and retain checkpoints. Failed-only selection remains unchanged. |
| `--test-attachment-scope <diagnostic\|all\|none>` | `diagnostic` | Select attachment metadata independently of result scope. Diagnostic selects `Failed,Error,Timeout,Aborted,Inconclusive,Blocked,Warning`; other rows are recorded as aggregate policy exclusions. Explicit `all` authorizes complete selected attachment lists without a numeric unlock; `none` excludes all attachment metadata. |
| `--max-test-attachments <long>` | `1000` (implicit) | Build-wide unattended attachment planning threshold. Remaining diagnostic fan-out is recorded as `test_attachment_limit` with exact same-request `--allow-large --resume` recovery. Explicit all scope proceeds incrementally. Resume/cache reads avoid additional provider calls. |
| `--helix-scope <suggested\|none>` | `suggested` | `suggested` follows Helix `suggestedFetches[]` from the evidence plan; `none` records a policy skip. |
| `--download-helix-files <glob>` | `null` | Stream matching uploaded files after metadata collection. The old inferred 50 MiB ceiling and ordinary cache retention target no longer deny an explicit file. Deliberate planning thresholds defer with `planning_deferred` and an exact same-scope `--allow-large` resume action. |
| `--max-file-bytes <long>` | legacy CLI value `52428800` | A deliberate Helix file planning bound when supplied explicitly; the implicit legacy value is not an access gate. `--allow-large` waives logical bounds. AzDO byte tools have no inferred per-object default. |
| `--max-total-bytes <long>` | `2147483648` | Optional retained-byte planning target across selected byte collection, including resumed files. `--allow-large` waives it; required/active evidence stays retained and actual storage checks still apply. |
| `--schema` | `false` | Print the `CollectManifest` JSON schema and exit. |

**Default collection policy:**

By default, the collector gathers build metadata, the full timeline, artifact metadata matching `--artifact-pattern`, the build logs list, the evidence plan, all Helix failure pages from that plan, full AzDO logs for failed/non-succeeded records, records with issues, and monitor records referenced by Helix failures, all test-run summaries, failed test results and their attachment metadata, and the evidence-plan Helix `suggestedFetches[]` (`helix_work_item`, full `helix_logs`, and `helix_files` metadata). The manifest also records source build fields, auth/replay metadata, cache root, policy, summary counts, and every attempt.

For large builds, opt into all result rows explicitly with `--test-scope all`. This does **not** select attachment lists for every passed result: the default diagnostic attachment policy remains in effect. The collector reports run counts, estimated/acquired rows, guard decisions, attachment completion/exclusion/limit counts, and five-second elapsed heartbeats during long acquisitions to stderr. `--json` prints only the final manifest to stdout.

By default, it does not download AzDO artifact ZIP/file bytes, binlogs, dumps, arbitrary Helix uploaded-file bytes, parsed TRX/xUnit derived summaries, search-result precomputations, MCP cursor/window variants, or any live fallback during offline replay. Helix uploaded-file metadata can still be collected through `helix_files`; pass `--download-helix-files <glob>` to cache and replay matching uploaded-file bytes offline.

**Manifest schema:**

The manifest is stable, versioned JSON with top-level fields `schemaVersion`, `kind`, `manifestId`, `hlxVersion`, `generatedAt`, `completedAt`, `command`, `source`, `auth`, `policy`, `cache`, `snapshot`, `complete`, `exitCode`, `incompleteDetails`, `summary`, and `attempts`. `kind` is `hlx.collect.azdo-build`; metadata-only manifests remain version `1`. Byte-enabled manifests use version `2` and add `byteDownloads` with selected outcomes, provenance, counters and recovery (including failures and deferrals). Manifest versions are separate from cache schema v1/v2 compatibility. Existing v1 manifests remain readable.

Each `attempts[]` entry has `id`, optional `parentId`, `phase`, `required`, `provider`, `operation`, `resource`, optional `cacheKey`, optional `completeCacheKey`, `startedAt`, `finishedAt`, `durationMs`, `attemptCount`, `outcome`, nullable `bytes`, optional `sha256`, optional `paging`, optional `error`, and optional `skip`. `outcome` is one of:

- `ok` — Fetch/read succeeded for the requested policy.
- `cached` — `--resume` reused a previous `ok`/`cached` attempt after verifying the cache key still exists.
- `recorded_failure` — A non-retried provider failure was recorded in negative-cache form and contributes to incompleteness when required.
- `failed` — A retried/transient acquisition exhausted the retry budget or an acquisition failed without a recordable provider error.
- `skipped` — The resource was intentionally not fetched by policy or cap.

`paging`, when present, contains `returned`, nullable `total`, `offset`, nullable `limit`, `complete`, `truncated`, and `next`. Byte planning deferrals use `skip.kind=planning_deferred` with an exact recovery argv; explicit empty byte selections are visible as required `no_matches` gaps. Attachment member matches are aggregated across the selected run/result attachment scope: a zero-byte matched member counts, but a selected ZIP/catalog with no matching members does not. Empty direct-download member selections remain valid successes. Other scopes retain `policy_excluded`, `not_selected`, `test_result_limit`, and `test_attachment_limit`. Historical `size_limit`/`total_size_limit` manifests remain readable, but new byte-planning deferrals do not use those labels as eligibility gates. Test-volume skips include requested counts, effective budgets, and remediation text; attachment exclusions are aggregated per run rather than adding one manifest row for every passed test. `policy.caps` records effective `maxTestResults` and `maxTestAttachments`, `policy.maxTestResultsExplicit` distinguishes consent from the default, and `policy.testAttachmentScope` records selected coverage. These additive fields preserve older manifest readability. `bytes` is `null` for skips. `error` reuses the `AcquisitionError` shape from [Errors and exit codes](#errors-and-exit-codes): `kind`, `provider`, `operation`, `resource`, optional `httpStatus`, optional `retryAfterSeconds`, optional `source`, optional `replayed`, optional `recordedAt`, and `message`.

`summary` contains `attempted`, `ok`, `cached`, `recordedFailure`, `failed`, `skipped`, and `bytes`. `auth.azdo.cachePartition` is the non-secret replay partition (`public` or `cache-xxxxxxxx`); `auth.azdo.replay` is `public` or `snapshot_partition`; `auth.helix.path` is `anonymous`, `environment`, or `stored-credential`. `snapshot.manifestPath` is `manifest/hlx-collect-manifest.json` when `--export` succeeds; the standalone manifest path is the `--manifest` value or `hlx-collect-manifest.json` inside the effective cache directory (which includes the auth-partition subdirectory, e.g. `public/`).

Before writing the final manifest/export result, the collector re-reads every `ok`/`cached` cache entry that has a `cacheKey`. Missing metadata, empty/corrupt raw AzDO log rows, and byte-count mismatches are downgraded to failed cache verification and make the manifest incomplete; missing Helix artifact evidence is reported as `artifact_missing`, while corrupt/size-mismatched evidence is reported as `fetch_failed` with `provider: "cache"`.

Trimmed real manifest example, generated from public build `1621192` with `--log-scope none --test-scope none --helix-scope none`:

```json
{
  "schemaVersion": 1,
  "kind": "hlx.collect.azdo-build",
  "source": {
    "provider": "azdo",
    "org": "dnceng-public",
    "project": "public",
    "buildId": 1621192,
    "definitionName": "runtime",
    "status": "completed",
    "result": "failed"
  },
  "auth": {
    "azdo": {
      "path": "AzureCliCredential",
      "cachePartition": "cache-7af1ee30",
      "replay": "snapshot_partition"
    },
    "helix": {
      "path": "anonymous"
    }
  },
  "policy": {
    "requiredOperations": [
      "azdo_evidence_plan",
      "get_build",
      "get_build_log",
      "get_timeline",
      "helix_suggested_fetches",
      "list_artifacts",
      "list_build_logs",
      "list_test_runs"
    ],
    "maxConcurrency": 6,
    "retry": {
      "maxAttempts": 3,
      "kinds": ["rate_limited", "timeout", "transport_error"],
      "initialDelay": "PT2S",
      "maxDelay": "PT30S"
    },
    "logScope": "none",
    "testScope": "none",
    "helixScope": "none"
  },
  "snapshot": {
    "exported": false,
    "validated": false,
    "validationErrors": [],
    "validationWarnings": []
  },
  "complete": true,
  "exitCode": 0,
  "incompleteDetails": [],
  "summary": {
    "attempted": 5,
    "ok": 5,
    "cached": 0,
    "recordedFailure": 0,
    "failed": 0,
    "skipped": 3,
    "bytes": 1546817
  },
  "attempts": [
    {
      "id": "azdo.artifacts",
      "phase": "azdo_root",
      "required": true,
      "provider": "azdo",
      "operation": "list_artifacts",
      "resource": { "org": "dnceng-public", "project": "public", "buildId": 1621192 },
      "outcome": "ok",
      "bytes": 137998,
      "paging": {
        "returned": 117,
        "total": 117,
        "offset": 0,
        "limit": null,
        "complete": true,
        "truncated": false,
        "next": null
      }
    },
    {
      "id": "azdo.logs",
      "phase": "azdo_logs",
      "required": true,
      "provider": "azdo",
      "operation": "get_build_log",
      "outcome": "skipped",
      "bytes": null,
      "skip": {
        "kind": "policy_excluded",
        "message": "AzDO log collection was disabled by --log-scope none."
      }
    }
  ]
}
```

**Exit codes:**

| Code | Meaning |
|------|---------|
| `0` | Collection completed and `complete == true`, or `--allow-incomplete` was supplied and every incomplete detail is policy-allowed. |
| `1` | Command/setup failure: invalid retry kind or delay, invalid policy values, running in eval mode, or snapshot export/validation failure. |
| `2` | Manifest was written, but required collection is incomplete: required fetch failure, recorded provider failure, unallowed required skip, or incomplete evidence-plan details such as unresolved/truncated Helix failures. |

**Retry behavior:** only `rate_limited`, `timeout`, and `transport_error` are retried by default. `--retry-count` is the total attempt count. `retryAfterSeconds` is honored for rate limits when present, even beyond `--retry-max-delay`, with a 1-hour safety ceiling; otherwise retries use exponential backoff from `--retry-initial-delay` bounded by `--retry-max-delay` with small jitter. Non-retried acquisition kinds such as `not_found`, `access_denied`, and `invalid_response` become `recorded_failure` attempts.

**Resume behavior:** `--resume` reads the existing manifest at the resolved manifest path. Prior `ok`/`cached` attempts are recorded as `cached` only if the referenced cache key still exists, and final cache verification still runs before export/manifest completion. Prior provider failures are reused as `recorded_failure` only when the matching negative-cache entry still exists and its kind is not selected by the current retry policy; otherwise they are refetched/retried. Policy changes are reflected in the newly written manifest.

**Resuming a run that used an implicit isolated cache:** if the original run was `--export` without `--cache-dir`, the collector populated a fresh, per-run temporary cache directory instead of the normal hlx cache root (see `--cache-dir` above), and that temporary directory is not reused automatically on a later invocation. Supplying `--manifest <path>` alone is not enough to resume it: the manifest only tells `--resume` which prior attempts to consider, while cache evidence is read from whatever `--cache-dir` resolves to on the new run (the normal hlx cache root by default — but a new invocation that again passes `--export` with no `--cache-dir` gets another fresh isolated root, not the original temporary directory or the normal root). To resume such a run, pass the original `--cache-dir`, which the prior run recorded in the manifest at `command.options.cacheDir` (and in the isolated-cache message printed to stderr: `No --cache-dir given with --export; collecting into an isolated cache directory: <path>`), together with `--resume --manifest <path-to-prior-manifest> --export <new-destination>`:

```bash
# Original run: no --cache-dir, so hlx used an isolated temp cache and reported it on stderr
hlx collect azdo-build 1621192 --export /tmp/snap-v1
# /tmp/hlx-collect-cache/<guid>/public/hlx-collect-manifest.json is the standalone manifest
# written inside that isolated cache directory's effective (partition) subdirectory
# (command.options.cacheDir records the <guid> root, not the partition subdirectory, in both copies)

# Resuming: reuse that recorded cache directory; passing the original --cache-dir alone makes
# hlx resolve the standalone manifest automatically, so --manifest can be omitted. Export to a
# NEW destination — never reuse /tmp/snap-v1/manifest/hlx-collect-manifest.json, which would
# overwrite snap-v1's exported manifest while leaving its database/artifacts stale.
hlx collect azdo-build 1621192 \
  --cache-dir /tmp/hlx-collect-cache/<guid> \
  --resume --export /tmp/snap-v2
```

If the temporary cache directory was already deleted (for example by OS temp-directory cleanup), no cache evidence remains to resume from, and the collector refetches everything as a fresh run. Runs started with an explicit `--cache-dir` do not have this limitation: pass the same `--cache-dir` again to resume.

## Snapshot Commands

### `hlx snapshot export <destination>`

Export the current cache as an offline eval snapshot. The snapshot preserves cache keys and can be replayed in eval mode (see `HLX_EVAL_SNAPSHOT` below). Current exports use snapshot schema v2.

The copied database's URL metadata is sanitized before publication; this does not rewrite or scan artifact contents. Referenced artifact bytes/logs are copied verbatim. On Unix, the published snapshot root/directories use mode `0700`, and its database/artifact files use `0600`.

```bash
hlx snapshot export /tmp/my-snapshot
```

The command prints:
- Source cache location
- Destination path
- Auth-scoped replay limitation (see below)
- Final summary with destination, database size, artifact count, and usage instructions

**Usage in eval mode:**

```bash
HLX_EVAL_SNAPSHOT=/tmp/my-snapshot hlx status <jobId>
HLX_EVAL_SNAPSHOT=/tmp/my-snapshot hlx azdo test-results <buildId> <runId>
HLX_EVAL_SNAPSHOT=/tmp/my-snapshot hlx mcp
```

In schema v2 snapshots, deterministic acquisition failures recorded during live population are exported with the cache. Recordable failure kinds are `not_found`, `access_denied`, and `invalid_response`; transient kinds (`rate_limited`, `timeout`, `transport_error`) are not recorded. During offline replay, recorded failures keep their original `kind`, `provider`, `operation`, `resource`, `httpStatus` (when known), and `message`, and add `source: "snapshot"`, `replayed: true`, and `recordedAt`.

Live mode never serves recorded failures as data. A later successful live fetch for the same cache key deletes the recorded failure. A snapshot miss for a key that was never collected is reported separately as `kind: "not_in_snapshot"`, `provider: "cache"`, `source: "snapshot"`.

**AzDO replay partition selection:**

The snapshot preserves AzDO cache keys and replays them without AzDO credentials. Eval mode does not need `AZDO_TOKEN` or `az login`; instead, it selects the non-secret AzDO cache partition embedded in the snapshot:

- `public` for anonymous/public AzDO entries.
- `cache-xxxxxxxx` for entries collected with an authenticated AzDO identity such as `AZDO_TOKEN`, `AzureCliCredential`, or `az` CLI fallback.

Collector exports also record that partition in `manifest/hlx-collect-manifest.json` as `auth.azdo.cachePartition`; authenticated collector snapshots use `auth.azdo.replay: "snapshot_partition"`. Selection follows this precedence:

1. `HLX_EVAL_AZDO_PARTITION=public` or `HLX_EVAL_AZDO_PARTITION=cache-xxxxxxxx`, if set. If the snapshot's cache contains any discovered AzDO partitions and the requested one isn't among them, selection fails.
2. Otherwise, the partition recorded in `manifest/hlx-collect-manifest.json` (`auth.azdo.cachePartition`), if a manifest is present. This is the common case for collector-exported snapshots and needs no environment variable.
3. Otherwise, if the snapshot's `cache.db` contains exactly one AzDO partition, hlx selects it automatically.
4. Otherwise, if it contains more than one AzDO partition with no explicit selector or manifest to disambiguate, hlx fails closed until `HLX_EVAL_AZDO_PARTITION` selects one.
5. Otherwise (no partitions discovered and nothing else matched), hlx defaults to `public`.

`HLX_EVAL_AZDO_PARTITION` is only *required* for case 4: an ambiguous snapshot with multiple AzDO partitions and no recorded manifest selection.

### `hlx snapshot validate <snapshotPath>`

Validate a snapshot directory for use with `HLX_EVAL_SNAPSHOT`. Checks:
- Single-link SQLite database ownership (no hard-link aliases)
- Database integrity and schema version
- Schema v2 acquisition-failure table and indexes
- SQLite sidecar absence (`-wal`, `-shm`, `-journal` files)
- Empty/corrupt NUL-prefixed raw AzDO log metadata rows
- Artifact references and file sizes

```bash
hlx snapshot validate /tmp/my-snapshot
```

Exit codes:
- `0` — Snapshot is VALID
- `1` — Errors found (INVALID)

Output includes:
- Warnings (if any) — informational issues that don't block usage
- Errors (if any) — validation failures
- Metadata entry count
- Artifact entry count
- Acquisition error entry count
- Missing artifact files count

Schema v1 snapshots remain valid, but validation prints a compatibility warning because v1 predates recorded acquisition failures. Missing v1 entries replay as `not_in_snapshot` rather than the original provider failure.

**Intended workflow:** `snapshot export` → `snapshot validate` → offline run with `HLX_EVAL_SNAPSHOT`.

### Scanner workflow

Treat a scanner "bundle" as the existing offline cache snapshot plus the collector manifest, not a separate artifact format. Collect in CI while live credentials and network are available, upload the snapshot, then investigate anywhere without AzDO credentials:

```bash
hlx collect azdo-build "$BUILD_ID_OR_URL" --export /tmp/my-snapshot
# upload /tmp/my-snapshot to the scanner/investigation environment
env -u AZDO_TOKEN HLX_EVAL_SNAPSHOT=/tmp/my-snapshot hlx mcp
```

For `dnx`-based MCP configs, set `HLX_EVAL_SNAPSHOT` in the MCP server environment and use the same command/args as live mode (`dnx --yes lewing.helix.mcp`; MCP mode is the default when no subcommand is given). Offline replay reads only the snapshot cache and selected AzDO partition; it does not require `AZDO_TOKEN` or `az login`.

Read `/tmp/my-snapshot/manifest/hlx-collect-manifest.json` before launching or evaluating the scanner. `complete: true` means all required resources for the selected policy were fetched or policy-skipped. `complete: false` with `exitCode: 2` means the snapshot is usable but has declared gaps; inspect `incompleteDetails[]` and `attempts[]` to decide whether to upload, retry with `--resume`, change policy, or fail the scan.

Offline replay distinguishes provider failures from collector gaps. A provider failure recorded during collection replays with its original `error.kind` plus `source: "snapshot"` and `replayed: true`; retrying offline will return the same recorded failure. A resource that was never collected returns `kind: "not_in_snapshot"`, `provider: "cache"`, which means the manifest/snapshot is missing that key and must be recollected live (or deliberately skipped in policy).

## Utility Commands

| Command | Description |
|---------|-------------|
| `hlx mcp` | Start MCP server over stdio (also the default when no command is given) |
| `hlx cache status` | Show cache size, entry count, oldest/newest entries |
| `hlx cache clear` | Wipe all cached data |
| `hlx llms-txt` | Print CLI documentation for LLM agents |

## Errors and exit codes

Provider acquisition failures use a stable `AcquisitionError` shape across CLI JSON and MCP structured errors. The wire values for `error.kind` are:

| `kind` | Meaning |
|--------|---------|
| `not_found` | The requested provider resource or eval-mode cache entry was not found. |
| `access_denied` | Authentication or authorization failed. |
| `rate_limited` | The provider returned a rate-limit response. |
| `timeout` | The provider operation timed out. |
| `transport_error` | Network transport failed or the provider returned an unclassified non-success HTTP status. |
| `invalid_response` | The provider/cache returned malformed, empty, corrupt, or otherwise unusable data. |
| `not_in_snapshot` | Eval mode could not find the requested cache entry in the offline snapshot. |

`error.provider` is `azdo`, `helix`, or `cache` (eval-mode snapshot misses and corrupt cache entries). Every error has `kind`, `provider`, `operation`, `resource`, and `message`; `httpStatus`, `retryAfterSeconds`, `source`, `replayed`, and `recordedAt` are present only when known. `source: "snapshot"` means the error came from eval-mode snapshot replay. `replayed: true` means the provider failure was observed and recorded during live collection, then replayed offline. The `resource` object contains operation-specific identifiers such as `org`, `project`, `buildId`, `logId`, `jobId`, `workItem`, or cache `key`; URL query strings and fragments are redacted from resource string values.

CLI commands with `--json` wrap hard acquisition failures as:

```json
{
  "ok": false,
  "error": {
    "kind": "not_found",
    "provider": "azdo",
    "operation": "get_build",
    "resource": {
      "org": "dnceng-public",
      "project": "public",
      "buildId": 999999999
    },
    "httpStatus": 404,
    "message": "AzDO get_build not found for org=dnceng-public, project=public, buildId=999999999 (HTTP 404)."
  }
}
```

The example above is from:

```bash
cd src/HelixTool
DOTNET_ROLL_FORWARD=Major dotnet run -- azdo build 999999999 --json
echo exit=$?
# exit=1
```

A recorded provider failure replayed from a schema v2 snapshot keeps its original provider failure shape and adds snapshot replay metadata. This example was captured after populating an anonymous/public cache with `azdo build 1621466 --json` and `azdo log 1621466 999999 --json`, exporting the snapshot, then replaying the same missing log offline:

```json
{
  "ok": false,
  "error": {
    "kind": "not_found",
    "provider": "azdo",
    "operation": "get_build_log",
    "resource": {
      "org": "dnceng-public",
      "project": "public",
      "buildId": 1621466,
      "logId": 999999
    },
    "source": "snapshot",
    "replayed": true,
    "recordedAt": "2026-10-02T18:07:29.635097+00:00",
    "message": "Build log 999999 for build 1621466 returned an empty body, but the log ID was absent from the build log metadata and timeline log references."
  }
}
```

A key that was never collected into the snapshot is different: it is a collector gap and returns `not_in_snapshot` from provider `cache`:

```json
{
  "ok": false,
  "error": {
    "kind": "not_in_snapshot",
    "provider": "cache",
    "operation": "get_build",
    "resource": {
      "org": "dnceng-public",
      "project": "public",
      "buildId": 999999999
    },
    "source": "snapshot",
    "message": "Snapshot does not contain cache entry for get_build."
  }
}
```

MCP tool failures return a normal tool result with `isError: true`, human text in `content[0].text`, and the same machine-readable error nested under `structuredContent.error`:

```json
{
  "isError": true,
  "content": [
    { "type": "text", "text": "AzDO get_build_log not found for org=dnceng-public, project=public, buildId=12345, logId=7 (HTTP 404)." }
  ],
  "structuredContent": {
    "error": {
      "kind": "not_found",
      "provider": "azdo",
      "operation": "get_build_log",
      "resource": {
        "org": "dnceng-public",
        "project": "public",
        "buildId": 12345,
        "logId": 7
      },
      "httpStatus": 404,
      "message": "AzDO get_build_log not found for org=dnceng-public, project=public, buildId=12345, logId=7 (HTTP 404)."
    }
  }
}
```

Callers own retry/skip policy. `rate_limited` can include `retryAfterSeconds`, but `hlx` does not automatically decide whether a caller should retry, skip a resource, or fail a larger collection. For scripts and scanners, treat `not_in_snapshot` as a collection gap: fetch the resource live and export a new snapshot, or record a deliberate skip in your manifest. Treat `replayed: true` as a provider failure observed at collection time, not an offline collection gap.

Exit codes:

| Code | Meaning |
|------|---------|
| `0` | Success. Genuinely empty successful results remain successes: for example, a real empty work-item file list or an empty successful search/list result is not converted into an error. |
| `1` | Hard command or acquisition error, including validation failures, provider errors, auth failures, invalid/corrupt cache entries, malformed provider JSON, and empty provider responses where a JSON object/list was required. |
| `2` | Bounded output was written but is incomplete/truncated. For AzDO list commands, this means the JSON envelope has `truncated == true` and `--allow-truncated` was not supplied. For evidence plans, this means `complete == false` because artifact mapping is ambiguous/missing, output was truncated, monitor data was unparseable/unresolved, or Helix-failure paging returned a partial page. |

When a direct build-log body is empty, hlx validates the logId against the build's logs list and timeline record.log.id; if the logId exists in neither, the operation fails with kind=not_found, provider=azdo, operation=get_build_log. If the logId exists, an empty log is a successful result. Empty full logs are not cached.

## Environment Variables

| Variable | Purpose |
|----------|---------|
| `HELIX_ACCESS_TOKEN` | Helix API token (overrides stored credential) |
| `AZDO_TOKEN` | Azure DevOps PAT (overrides Azure CLI auth) |
| `AZDO_TOKEN_TYPE` | Optional `AZDO_TOKEN` classification override. Use `pat` or `bearer` when live AzDO token auto-detection misclassifies the token. Snapshot replay does not require this variable. |
| `HLX_EVAL_SNAPSHOT` | Path to a snapshot directory (created with `hlx snapshot export`) for offline replay mode. When set, hlx loads the snapshot's cached data instead of making live API calls. Overrides all cache configuration and auth. |
| `HLX_EVAL_AZDO_PARTITION` | Optional eval-mode AzDO cache partition selector. Use `public` or `cache-xxxxxxxx` when a snapshot contains multiple AzDO partitions, or to override automatic single-partition/manifest selection. |
| `HLX_CACHE_MAX_SIZE_MB` | Max cache size in MB (default: 1024, set to `0` to disable caching). File evidence delivery has a separate 25% soft sub-budget and 24-hour pins; with `0`, delivery still works under the per-user base cache root’s `delivery-ephemeral/` with a 256 MiB soft budget. `hlx collect azdo-build` requires caching and rejects `0`. |
| `HLX_DISABLE_FILE_SEARCH` | Set to `true` to disable file content search tools |
| `HLX_API_KEY` | Require API key (`X-Api-Key` header, constant-time compare; missing/wrong key → `401`) for HTTP MCP server access. Required to listen on any non-loopback address. The server's `HELIX_ACCESS_TOKEN` and shared AzDO credential are used only for requests authenticated with this key. |
| `HLX_ALLOWED_HOSTS` | HTTP MCP server: comma- or semicolon-separated `Host` header allowlist. Falls back to ASP.NET `AllowedHosts`, then `localhost;127.0.0.1;[::1]`. Disallowed hosts get `400` (blocks DNS rebinding). |
| `HLX_ALLOWED_ORIGINS` | HTTP MCP server: comma-separated browser `Origin` allowlist (default empty). Requests with any other `Origin` get `403`; requests without `Origin` (non-browser clients) are unaffected. |

## Failure Categorization

Failed work items are automatically classified: **Timeout**, **Crash**, **BuildFailure**, **TestFailure**, **InfrastructureError**, **AssertionFailure**, or **Unknown**. The category appears in `status`, `work-item`, and `batch-status` output.

## Finding Helix Job IDs

Helix job IDs appear in Azure DevOps build logs. Look for "Send to Helix" or "Wait for Helix" tasks — the job ID is a GUID in the log output.
