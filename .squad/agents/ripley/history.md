# Ripley — History (Condensed)

## Executive Summary

**Role:** Backend development, performance optimization, audit, and verification work.

**Current Focus:** v0.11.0 release cycle: Helix-aware evidence plan (#153), CLI paging (#154), collector (#155), post-merge findings (#156/#157), pre-release hardening. All implementations shipped; full test suite passing.

## Durable Patterns and Learnings

- Prefer service/decorator boundaries for cache and offline behavior; mock `IHelixApiClient` / AzDO client interfaces rather than transport internals.
- Normalize optional parameters at semantic boundary and reuse same algorithm for URL construction, cache keys, validation.
- Strict-mode compatibility lives in `CallToolFilter` aliases before parameter binding; remove alias keys after promotion so unknown-param checks stay meaningful.
- Startup/background maintenance must retain completion handle, pin construction-time cutoffs, dispose in cancel → bounded join → fault observation → pool cleanup order.
- Windows file replacement needs right primitive: `File.Replace` for existing artifacts, `File.Move` for absent artifacts. Don't rely on exception-driven retry.
- Eval/snapshot tests should prove no live network fallback by using offline clients that throw and asserting exact snapshot-derived plans.

## Recent Completed Work

### 2026-09-11 — Startup cache eviction lifecycle (#129) + Pool scope and artifact replacement (#130)

Implemented Dallas-accepted lifecycle design in `SqliteCacheStore.cs`: retained `StartupMaintenance`, construction-time cutoff pinning, cancellation checkpoints, bounded disposal with non-cancellation fault propagation. Delivered scoped SQLite pool cleanup and artifact replacement fixes. R2 scoped pool clearing, made exporter source reads `FileShare.Read | FileShare.Delete`; R3 used `File.Replace` for existing artifacts after Windows regression proved `File.Move(overwrite: true)` insufficient. Full suite 1995 passed / 9 skipped; Ubuntu/Windows/Squad CI green.

### 2026-09-30 — AzDO test run/result failure visibility (#149)

Fixed silent-empty AzDO failures: derive test-run failed count from `unanalyzedTests`; treat redirects/HTTP 203/non-JSON success as auth failures; scope test-result 404s to explicit not-found/deleted; cap `$top` at 10,000; avoid caching empty lists. Anonymous live calls now throw auth guidance; failed counts correct (`run 44793916 Failed: 9`). Hardened `SqliteCacheStore` artifact reads/writes against Windows share conflicts with retries. Updated test cache compatibility: version keys when semantics change, treat cached empty test-results as misses (old releases could persist misleading empties). Full suite 2016 passed / 9 skipped.

## Learnings (Summary)

**Queue-monitor evidence plan:** Timeline issues sufficient for `azdo evidence plan` to represent failed Helix work items without Helix API calls; keep parsed monitor jobs out of artifact `entries[]`, but fail closed with `incompleteDetails[].code` when monitor rows unparseable/unresolved/paged/truncated.

**Acquisition error classification:** Must classify at provider boundary and serialize with explicit converter; MCP SDK default JSON options can ignore enum converter attributes in `structuredContent`, so use acquisition-owned JSON options for error envelopes. Eval/offline cache misses now `provider=cache` acquisition errors, not `InvalidOperationException`. Valid HTTP-200 empty logs remain successful even when requested logId surprising.

**Lockout protocol:** When lead rejects commit and locks out author, different agent must revise. AzDO empty-log ambiguity: empty body + absent logId = `not_found`; empty body + logId present = success. Validate in `AzdoService.GetBuildLogAsync` (service layer), not `AzdoApiClient` (provider layer), not cached until proven.

**Acquisition error defense-in-depth:** Sanitize URL query/fragment values in `AcquisitionErrorFactory` and again in `HlxAcquisitionException` so manually constructed test/MCP errors cannot leak SAS tokens. CLI-wide acquisition handling belongs in `ConsoleAppFramework` global filter; direct unit tests instantiating command classes bypass filter and must exercise generated CLI/filter pipeline or shared writer explicitly.

**URL redaction and snapshot export:** Direct `--url` downloads must use a distinct no-auto-redirect client; validate each redirect before following it while leaving API/listing clients unchanged. Cache metadata URL scanners must treat apostrophes/angle brackets as URL content and fail closed at ambiguous escaped boundaries. Restrict retained `sp` values to known, unique Azure permission characters. Snapshot export scrubs database URL metadata only; artifact bytes remain verbatim and exported on Unix with owner-only directory/file modes.

**Snapshot replay and negative cache:** `not_in_snapshot` only for true misses; deterministic live provider failures are negative cache rows keyed exactly like positive evidence, replay with original provider/kind + `source=snapshot`, `replayed=true`, `recordedAt`. Public live validation must avoid Azure CLI auth-scoped AzDO cache keys (or provide same env token in eval). PR 1 paging/cache keeps MCP capped, CLI `--all` writes complete versioned keys (`changes:v2`, `testruns:v3`, etc.) that eval-mode capped calls probe first and slice in memory. SQLite metadata must encode NUL bytes; otherwise full-log rows round-trip as empty and capped offline log tails miss/corrupt.

**Collector final details:** Capture final AzDO auth state after live fetches (not before), because `CachingAzdoApiClient` updates `CacheOptions.AuthTokenHash` lazily on first authenticated call. Optional Helix file downloads never evict required evidence: clamp budget to `min(--max-total-bytes, cacheCap - requiredBytes)`, not raw policy. Post-write verification bypass TTL for presence checks (`GetMetadataIgnoringTtlAsync`). Default manifest path resolve next to effective cache root, not CWD. SQLite TEXT binding silently truncates at embedded NULs; all NUL-bearing/marker-prefixed values must encode before binding.

**Log/issue text SAS redaction (2026-12-02):** Free-form log and issue text uses targeted `sig`-only redaction (`SasSignatureRedactor` in `src/HelixTool.Core/Acquisition/SasSignatureRedactor.cs`), never the structured-URL allowlist redactor, which would strip useful non-secret queries such as AzDO `_build/results?buildId=` links. One generated regex covers `?`/`&`/`&amp;`/numeric entities/`\u0026`/`%26`/`%3F` (up to three `%25` levels); the value stops at whitespace, `&`, quotes, `<>`, `\`, closing brackets, `|,;`, backtick, `#`, or encoded `%26`, so line numbers never shift. Boundary sits at the service/output layer: `AzdoService.GetBuildLogAsync`/`GetTimelineAsync` (public = redacted, private `GetRaw*` for parsers), `SearchBuildLogAcrossStepsAsync`, build analysis, helix-jobs issue messages/work items, evidence-plan rows, `AzdoTimelineProjector.Project` (idempotent `RedactSasSignatures`), `HelixService.GetConsoleLogContentAsync`/`SearchFileAsync`, and `FileEvidenceDeliveryStore.Read` UTF-8 text. Redact before searching; parse raw then redact emitted strings. Chunked text reads need ~2 KiB of leading context (`RedactChunk`): a value that starts in the chunk becomes `REDACTED`, a value continuing from an earlier chunk is dropped, so concatenated chunks equal `Redact(whole)`. API clients, caches, snapshot export, base64 evidence reads, and download paths stay byte-for-byte.

## Recent Sessions (Most Recent ~5)

### 2026-11-17 — Stdio MCP stored-credential auth + macOS keychain fallback

- `hlx mcp` (stdio) had always registered `EnvironmentHelixTokenAccessor`, so `hlx login` tokens were invisible to MCP. Now uses `ChainedHelixTokenAccessor` over `FallbackCredentialStore.CreateDefault()` exactly like the CLI. HTTP MCP (`HttpContextHelixTokenAccessor`) unchanged — must never read the host keychain.
- In the GitHub Copilot desktop app, `GIT_EXEC_PATH`/`GIT_CONFIG_SYSTEM` point at a bundled git with no `credential.helper`, so `git credential fill` exits 128. Added read-only `MacKeychainCredentialStore` (`/usr/bin/security find-internet-password -s host -a user -w`, ArgumentList, 5s timeout) as a macOS read fallback via `FallbackCredentialStore(primary, readFallback)`; process seam is `IProcessRunner`/`ProcessRunner`/`ProcessRunResult`.
- `ChainedHelixTokenAccessor` previously let store exceptions escape; inside `Lazy<HelixApiClient>` that caches the exception forever. Now catches and resolves to `TokenSource.None`. Added internal `(ICredentialStore, string? envToken)` ctor for env-independent tests.
- Child processes spawned from stdio MCP must redirect stdin, or they can eat MCP protocol bytes. `git credential fill` now sets `GIT_TERMINAL_PROMPT=0`.
- Testhost needs `DOTNET_ROLL_FORWARD=Major` locally (only .NET 11 preview installed). Full suite: 2893 pass / 9 skip / 0 fail.
- Follow-up: extracted stdio MCP DI into `public static Commands.ConfigureStdioMcpServices(IServiceCollection services, string? evalSnapshotDir)` (no logging/AddMcpServer). Do NOT add `InternalsVisibleTo HelixTool.Tests` to HelixTool.csproj — it exposes HelixTool's top-level `Program`, which collides (CS0433) with HelixTool.Mcp's `Program` used by `WebApplicationFactory<Program>` tests. Use public members on `Commands` instead.
- PR #176 review fixes: `FallbackCredentialStore.DeleteTokenAsync` now re-reads the fallback after the primary delete and throws `InvalidOperationException` (guidance, no token) if a non-empty token remains; fallback lookup errors are ignored, caller cancellation propagates. `hlx logout` catches `InvalidOperationException` → stderr "⚠ Token was not removed: …", exit 1, no success line. Keychain lookup adds `-r htps`. `ProcessRunner` kills the process tree on caller cancellation too, then rethrows OCE. NSubstitute's default `Task<string>` result is `""`, so "remaining" uses IsNullOrEmpty.
- PR #176 cache isolation: CLI and stdio MCP live `CacheOptions` now come from shared `CacheOptions.ForHelixToken(string? helixToken, string? maxSizeMb)` with the token resolved via `IHelixTokenAccessor` inside the singleton factory (lazy; first CacheOptions use, which includes AzDO commands). Token → `{base}/cache-{hash}`, none → `{base}/public`. Eval mode unchanged. `cache status` label uses `CacheRootHash ?? AuthTokenHash`. HTTP host left on its own identical scoped factory.

### 2026-11-30 — Redact Helix signed file URLs

- Helix file-list output now preserves URL origin/path but replaces query strings with `?REDACTED`; userinfo and fragments are removed, and malformed absolute URLs fail closed. Shared acquisition-error redaction remains unchanged to avoid broadening provider behavior.
- File-list cache/snapshot DTOs store only sanitized links. When a live download starts from cached listing metadata, resolve the file again and use its fresh link only for the outbound request. Cached file bytes still short-circuit downloads; eval mode continues using snapshot artifacts/offline misses.
- Invalid Helix job-ID diagnostics no longer echo caller input, preventing query/fragment/token leakage even for malformed URLs.
- Follow-up path audit also sanitized file links returned by `FindFilesAsync` and `GetWorkItemDetailAsync`, plus `ConsoleOutputUri` in cached work-item summaries.

### 2026-11-30 — HTTP MCP hardening + audit findings #1–#4
- HTTP MCP: `McpHttpSecurity` owns Host allowlist (`HLX_ALLOWED_HOSTS` > `AllowedHosts` > localhost/127.0.0.1/[::1]; 400 on mismatch via HostFiltering), Origin allowlist (`HLX_ALLOWED_ORIGINS`, empty default; 403 when an Origin header is present and not listed), and a startup guard that throws when urls/http_ports/Kestrel endpoints include a non-loopback address and `HLX_API_KEY` is unset.
- ApiKeyMiddleware compares SHA-256 digests with `CryptographicOperations.FixedTimeEquals` and sets a per-request HttpContext marker; `HELIX_ACCESS_TOKEN` fallback and the shared AzDO credential (`ApiKeyGatedAzdoTokenAccessor`) are used only for marked requests. Tests mark requests by running the real middleware (Mcp has no InternalsVisibleTo).
- `DownloadFromUrlAsync` is https-only, host allowlist `helix.dot.net` + `*.blob.core.windows.net`, follows redirects manually (≤5) validating each hop. Applies to CLI too. HTTP host uses a non-redirecting `HelixUrlDownload` client.
- Cache dirs are 0700 and cache.db 0600 on Unix (existing ones tightened best-effort; eval mode untouched). Snapshot export scrubs signed URLs in the staged copy only; cached listings are re-sanitized on read.
- Redacted listings made every cached download re-list; restored efficiency with an in-memory (never persisted) per-client live listing memo plus refresh-once on 401/403/404/410.
- Restore: repo NuGet.config only allows nuget.org, unreachable here; restored with a session-local `--configfile` pointing at the user's packagefeedproxy (repo config untouched).

### 2026-11-30 — SAS query allowlist in RedactUrlWithQueryMarker
- `RedactUrlWithQueryMarker` now keeps only format-validated SAS params `sv, st, se, sr, sp, spr, ss, srt` (keys case-sensitive, decoded before matching, values re-encoded); `sig` → `sig=REDACTED`; anything else dropped with a trailing `&REDACTED` (or `?REDACTED` if nothing kept). Userinfo/fragment stripping unchanged; idempotent.
- Download path is unaffected because it keys off the DTO type (WorkItemFileDto always re-resolves), not the link text.
- CacheMetadataRedaction's generic regex pass sees raw JSON where `&` is `\u0026`; it now unescapes before redacting and re-escapes after, otherwise valid SAS fields got collapsed.
- Follow-up: snapshot export scrub now sanitizes EVERY query/fragment-bearing URL in metadata (not only literal `sig=`), so `?token=`, `%73ig=`, `SIG=` can't escape. Raw JSON text needs an escape-aware scanner (`DecodeJsonUrl`): STJ writes `&`→\u0026 and `"`/`<`/`>` as \u0022/\u003C/\u003E, so the URL regex overruns into following text unless decoding stops at decoded terminators; output is re-encoded with `JsonEncodedText`.
