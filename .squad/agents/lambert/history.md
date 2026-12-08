# Lambert — History (Condensed)

## Executive Summary

**Role:** Integration testing, CCA follow-up fixes, code review patterns, and test architecture.

**Current Focus:** v0.11.0 release cycle: Helix-aware evidence plan (#153), CLI paging (#154), collector (#155), post-merge findings (#156/#157). All major test suites passing; release shipped.

## Durable Test Patterns

- Prefer deterministic observable end-state over sleeps, retries, or race-outcome assertions. If a background task is part of contract, expose/await an internal completion handle rather than adding public hooks.
- Public APIs can mask low-level behavior under test; inspect SQLite rows directly when API TTL filters would hide whether startup cleanup actually deleted data.
- Disk-to-disk SQLite backup can copy WAL journal-mode headers; force `journal_mode=DELETE` when a clean snapshot fixture is required.
- Regression-first methodology is valuable for platform defects: write a Windows-only discriminator that fails pre-fix and turns green post-fix, with `[WindowsOnlyFact]` reporting a real skip on non-Windows platforms.
- Do not use test seams or global mutable hooks when existing reachable paths can produce the required failure deterministically.
- Keep assertion data in one fixture source when integration and unit tests share a scenario.

## Environment Note

Local runtime may be .NET 11 preview only while projects target `net10.0`; use `DOTNET_ROLL_FORWARD=Major` for builds/tests when needed.

## Learnings (Summary)

**Helix evidence-plan monitor coverage:** Live public timelines compact enough to distill into deterministic unit fixtures (build 1621192 monitor-only with `Monitor Helix Jobs` warning; build 1621133 combines same monitor + canceled leg + real artifact). Human CLI needs explicit `incompleteDetails[].code` rendering, not just `incompleteReasons`; otherwise deterministic collector failures (`monitor_unparseable`, `helix_failures_truncated`) invisible in non-JSON mode. Parser tests should cover direct GUID extraction, console fallback scoping, tree-line parsing, warning/tree dedupe separately from service tests.

**Acquisition error contract coverage (#152):** Added recorded/offline acquisition coverage for AzDO HTTP classification, Helix service classification, MCP structured error filtering/tool integration, CLI `--json` envelopes, cache failure non-persistence, eval/offline cache errors, `azdo_helix_jobs` fallback preservation. Assertions pin structured fields (`kind`, `provider`, `operation`, `resource`, `httpStatus`, `retryAfterSeconds`) not human message wording. Updated stale tests encoding old success-shaped behavior (`null`, `[]`, `string.Empty`) to #152 `HlxAcquisitionException`/structured acquisition contract while keeping legitimate empty successes green.

**Locked-out revisions:** Revised two rejected commits after Dallas locked out original author: paging contract falsely reported non-final pages as complete (revised: any partial page must fail closed with `helixFailuresTruncated=true`); AzDO HTTP 200 empty-body log ambiguity (revised: validate logId in logs-list or timeline, if absent throw `not_found`, prevent zero-length cache persistence). Both revised: 2095 full suite / 9 skipped; targeted #152 tests 98/98 passed.

**Snapshot miss and replay coverage:** Snapshot-miss tests assert wire kind (`"not_in_snapshot"`) and `source="snapshot"` not just enum names; keeps old `NotFound/cache` behavior visibly distinct at CLI/MCP boundaries. Negative replay coverage needs both storage-level and decorator-level assertions: store can persist rows correctly while `CachingAzdoApiClient`/`CachingHelixApiClient` still skip replay and fall through to `Offline*ApiClient`. Schema-v2 validation brittle around hand-written SQL; tiny hand-crafted v2 snapshot is good canary before relying on broader exporter tests.

**Collector stress test harness:** For collector command tests, use actual `CollectCommands` path once present, but keep fakes at `IAzdoApiClient`/`IHelixApiClient` + real caching decorators so snapshot consistency and negative replay tested through same cache keys MCP uses. Duplicate Helix monitor rows should be asserted at manifest/resource level (one attempt per tool/job/workItem, unique IDs) then through resume of both newly-written and hand-seeded legacy manifest with duplicate IDs. Streaming file-download regressions need stream that returns partial first read then throws from `ReadAsync`; with total bytes capped to sum of final successful downloads, leaked budget from failed reads becomes observable.

**Returned-text redaction vs. stored bytes (2026-12-02):** Test "redacted out, raw underneath" in one test: call the service/tool for redacted text, then read the same data through the caching decorator (`CachingAzdoApiClient.GetBuildLogAsync`, `CachingHelixApiClient.GetConsoleLogAsync`) or an eval-mode replay of an exported snapshot and assert exact raw bytes. To red-check without touching a shared tree, `git archive HEAD | tar -x` into the session `files/` folder, copy the new tests in, restore with the proxy config, and run there; mutate that scratch copy (not the real tree) to prove byte-for-byte assertions catch redaction pushed into the cache or base64 path. Uploaded-file search leaks one empty `helix-<job8>-<guid>` temp directory per call; snapshot that glob before/after and delete new ones in `Dispose`.

## Recent Sessions (Most Recent ~5)

### 2026-11-17 — Stored-credential fallback tests (166cce4)

Added 14 cases: `FallbackCredentialStoreTests` (6), `MacKeychainCredentialStoreTests` (5, incl. LF/CRLF theory), and `ChainedHelixTokenAccessorTests` (3, appended to `Helix/HelixTokenAccessorTests.cs`). All use NSubstitute doubles for `ICredentialStore`/`IProcessRunner` and the internal `(store, envToken)` ctor, so no real Keychain, git credential, or `HELIX_ACCESS_TOKEN` is touched. Red-checked `StoreThrows_ResolvesToNoneInsteadOfThrowing` by temporarily removing the accessor's catch: it fails pre-fix. Full suite: 2907 passed/0 failed/9 skipped.

Learning: when temporarily reverting a production file via `cp`/`mv` backup, the restored file keeps an older mtime than the build output, so MSBuild skips recompiling and tests run against the stale (reverted) DLL. `touch` the restored file before re-running.

Skipped the stdio MCP DI-wiring test: `Mcp()` builds and runs its host inline, so asserting `IHelixTokenAccessor` resolves to `ChainedHelixTokenAccessor` needs a production refactor (e.g. extract an internal `ConfigureStdioMcpServices(IServiceCollection)`). Proposed, not implemented.

### 2026-11-17 — Stdio MCP auth wiring test (6e4f72a)

Added `StdioMcpServiceWiringTests.LiveMode_ResolvesChainedTokenAccessorOverFallbackCredentialStore` in `Helix/HelixTokenAccessorTests.cs` using Ripley's extracted `Commands.ConfigureStdioMcpServices(services, null)`. Asserts resolved types only; never calls `GetAccessToken`, so no git/keychain access. Red-checked by restoring the env-only `EnvironmentHelixTokenAccessor` registration (fails: Actual `EnvironmentHelixTokenAccessor`), then restored and touched Program.cs. Full suite: 2908 passed/0 failed/9 skipped.

### 2026-11-17 — PR #176 review follow-up tests (c3ff635)

Added 6 cases: `FallbackCredentialStoreTests` delete-verification (leftover token throws naming host without leaking token; null/empty theory succeeds; fallback lookup failure succeeds), `ProcessRunnerTests.CallerCancellation_ThrowsOperationCanceledAndKillsChild` (in `MacKeychainCredentialStoreTests.cs`, `[UnixOnlyFact]`), and `LogoutCommandTests` (in `Helix/HelixTokenAccessorTests.cs`; exit 1, "Token was not removed" on stderr, no success line). Red-checked against c3ff635~1 production files: 3 failed/9 passed (leftover delete, logout, process kill). Full suite: 2914 passed/0 failed/9 skipped.

Learning: to assert a child process is killed without a PID seam, give it a unique argument (e.g. `/bin/sleep 3000.<random6>`) and poll `pgrep -f`. A red run against unfixed code leaks that child; clean it up by PID afterwards. Pre-fix cancellation already threw OCE, so only the kill assertion discriminates.

### 2026-11-17 — Stdio cache partition isolation tests (53a6bc0)

Added 3 cases to `StdioMcpServiceWiringTests` (`Helix/HelixTokenAccessorTests.cs`): theory `LiveMode_CacheRootPartitionedByResolvedHelixToken` (token → `cache-{ComputeTokenHash}`, null → `public`) and `TokenedStdioCache_IsNotVisibleToUnauthenticatedHttpCacheOnSharedBase` (real SqliteCacheStore write in stdio tokened root, miss from CacheRootHash-null HTTP-style store on the same temp base). Wiring uses `ConfigureStdioMcpServices` plus a substitute `IHelixTokenAccessor` registered last (last registration wins), with `CacheRoot` set on the resolved singleton before any store is created. Red-checked against 53a6bc0~1 Program.cs: tokened case and isolation test fail; null case stays green as expected. Full suite: 2917 passed/0 failed/9 skipped.

### 2026-11-30 — Signed Helix URL redaction regressions

Added regressions across service, MCP, and CLI outputs, invalid job-URL diagnostics, cached file-list metadata, and downloads that must resolve fresh links. `git diff --check` passed. Targeted `dotnet test --no-restore` was blocked by NU1100: PackageSourceMapping excluded the available local cache sources and nuget.org was unavailable. The coordinator independently rebuilt Core successfully (0 warnings/errors); the targeted test suite remains unverified.

### 2026-12-02 — Monitor console-URL `sig` redaction tests (uncommitted)

Added `src/HelixTool.Tests/MonitorLogSignatureRedactionTests.cs` (49 cases, `[Collection("AzdoTokenEnv")]`, registered in `ProcessEnvironmentIsolationReviewRegressionTests`). It covers `azdo_log` (full, client-trimmed tail, and ranged tail), `azdo_search_log` (with and without `logId`), `azdo_search_timeline`, `azdo_timeline` (triage, full, and clipping inside a signature), `azdo_build_analysis`, `azdo_evidence_plan` (raw parse with redacted `details`; job GUID recovered from a `jobs/<guid>` console path), `azdo_helix_jobs`, `helix_logs`, and `helix_search` (console and uploaded file). It also checks `hlx_read_evidence` text, base64, and 5/16/61-byte chunk boundaries, 12 encoding and boundary rows, CR/LF boundaries, and the CI guide for every profile. Byte-for-byte negatives cover the AzDO log cache, the Helix console cache, snapshot export and eval replay, `DownloadConsoleLogAsync`, `DownloadFilesAsync`, and AzDO artifact member download. Red check against HEAD in a scratch copy: 43 of 48 failed. The 5 that passed are the expected unchanged/no-op rows and download negatives. A mutation check that redacted the AzDO cache write and base64 reads failed exactly 3 tests. With Ripley's change, the targeted run passed 52/52 and the full suite passed 3030 with 9 skipped. `git diff --check` was clean.
