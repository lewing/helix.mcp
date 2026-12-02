# Decisions

> Entries dated before 2026-11-25 were archived to decisions-archive.md on 2026-12-02.

---

### 2026-11-30: Redact signed Helix URLs before surfacing or persisting

_(Originally section 13 of Ripley's P0-1 implementation deviations note; the rest of that note is in decisions-archive.md.)_

On 2026-11-30, Larry directed: "let's not do that any more" and "you can replace them with a
known string." Replace Helix file URL query strings with the fixed `?REDACTED` marker in caller
results and cache metadata. Downloads may use fresh signed URLs internally only for the outbound
request; invalid job URL errors must not echo the original input.

### 2026-11-30: HTTP MCP hardening and secret-leak audit fixes
**By:** Ripley (approved by Larry Ewing via Copilot)

- **Host allowlist:** `HLX_ALLOWED_HOSTS` (comma/semicolon list) → else standard `AllowedHosts` config → else `localhost;127.0.0.1;[::1]`. Disallowed Host → **400** (ASP.NET HostFiltering).
- **Origin allowlist:** `HLX_ALLOWED_ORIGINS` (comma/semicolon list, trailing `/` ignored, case-insensitive). Default empty. Request with an `Origin` not in the list → **403**. No Origin header → allowed.
- **Startup guard:** if `urls`/`ASPNETCORE_URLS`/`--urls`, `ASPNETCORE_HTTP_PORTS`/`HTTPS_PORTS`, or `Kestrel:Endpoints:*:Url` include any non-loopback address (0.0.0.0, *, +, [::], IPs, hostnames) and `HLX_API_KEY` is unset → `InvalidOperationException` "Refusing to start…". With a key but no host allowlist configured → stderr warning to set `HLX_ALLOWED_HOSTS`.
- **API key:** constant-time comparison (SHA-256 + FixedTimeEquals). Missing/invalid → 401 (unchanged).
- **Server credentials:** `HELIX_ACCESS_TOKEN` fallback and shared AzDO credential (AZDO_TOKEN / az CLI / Azure Identity) are used only for requests authenticated via `HLX_API_KEY`. Without a key configured, clients must send their own `Authorization` header for Helix; AzDO is anonymous.
- **helix_download / download-url:** https only; hosts `helix.dot.net` and `*.blob.core.windows.net`; redirects validated per hop (max 5). Applies to CLI and stdio too.
- **Dockerfile** runs the `hlx` CLI (stdio), not the HTTP host, so the container is unaffected by the startup guard.
- **Snapshot export** scrubs signed URLs in the exported copy; Unix cache dirs 0700, cache.db 0600.

### 2026-11-30: Preserve only validated, non-secret SAS metadata

Approved by Larry Ewing. Surfaced Helix URLs keep only validated SAS fields: `sv`, `st`, `se`,
`sr`, `sp`, `spr`, `ss`, and `srt`. The `sig` value becomes `REDACTED`; every other parameter is
dropped, with `&REDACTED` indicating removed fields. Userinfo and fragments are stripped. Free-text
error redaction continues to remove URL queries entirely.

Snapshot export applies the same sanitizer to every absolute HTTP(S) URL with a query or fragment
in exported cache metadata, including legacy URLs and URLs without a literal `sig=` parameter.
The source cache remains unchanged; non-SAS query strings in exported metadata are also removed.

### 2026-12-02: Helix security hardening remediation
**Requested by:** Larry Ewing
**Status:** Implemented; pending team review

#### Decision

- Keep direct URL downloads on a dedicated `HelixUrlDownload` client with automatic redirects disabled. Preserve the existing shared `HelixDownload` client for Helix API and listing-link traffic.
- Treat apostrophes, angle brackets, and escaped URL characters as part of the URL token while scrubbing cache metadata. If escaped boundaries make the extent ambiguous, redact the URL token rather than retaining a possible query or fragment.
- Retain only SAS permission strings made from known Azure permission characters, with no duplicates and matching a recognized service/account permission order; this is not full resource-specific SAS validation.
- On Unix, create snapshot directories as `0700` and snapshot database/artifact files as `0600`.
- Sanitize URLs in exported database metadata, but preserve referenced artifact bytes verbatim. Snapshot export does not claim to content-scan or redact logs/artifacts.

#### Verification

Regression tests cover redirect behavior through stdio registration, metadata boundary handling and source immutability, malformed free-text URLs, permission filtering, and Unix snapshot modes. Targeted results are recorded in the implementing session report.

### 2026-12-02: Redact SAS signatures in returned log and issue text
**By:** Ripley (requested and design-approved by Larry Ewing)
**Status:** Implemented; pending team review

#### Context

The arcade "Monitor Helix Jobs" task writes failed work-item warnings with `Console:` links to
container-scoped, read+list SAS URLs (about seven days) into AzDO task logs and timeline issues.
`azdo_search_log` returned those signatures verbatim in `matches[].Line`/`Context`, copying a
credential into the agent transcript. Agents do not need the signed URL: the same warning carries
the Helix job GUID and work-item name for `helix_logs(jobId, workItem)`.

#### Decision

1. **Targeted `sig`-only redaction for free-form text.** `SasSignatureRedactor.Redact`
   (`src/HelixTool.Core/Acquisition/SasSignatureRedactor.cs`) replaces only the `sig` value with
   `REDACTED`. The URL and other query parameters stay intact. The structured-URL allowlist redactor
   (`RedactUrlWithQueryMarker`/`RedactSensitiveUrls`) is not used for log text because it removes
   useful non-secret queries such as AzDO `_build/results?buildId=...&view=...` links.
   - One generated, case-insensitive regex covers `?sig=`, `&sig=`, `&amp;sig=`, `&#38;`/`&#x26;`,
     `\u0026sig=`, and percent-encoded `%26sig%3D`/`%3Fsig%3D` (up to three `%25` nesting levels).
   - The value ends at whitespace, `&`, a quote, `<`, `>`, `\`, `)`, `]`, `}`, `|`, `,`, `;`,
     a backtick, `#`, or encoded `%26`, so it never consumes a line break or following text. Line
     counts and line numbers are unchanged. Matching is linear, and text with no `sig` token takes
     a fast path that returns the original instance.
2. **Redact before searching.** `azdo_search_log` (single step and ranked across steps),
   `helix_search` (console and uploaded files), and `azdo_search_timeline` search redacted text, so
   a pattern cannot probe the secret and matches and context are already redacted.
3. **Parse raw, then redact emitted strings.** Monitor parsing (job IDs recovered from
   `jobs/<guid>` console URL paths) runs on provider text. `azdo_evidence_plan` `helixFailures[]`
   (details, job name, leg, queue, state, work item and its `suggestedFetches`), `azdo_helix_jobs`
   messages and failed work items, and `azdo_build_analysis` `unmatchedFailures` and the
   `matchedFailures` message fallback are redacted on output. `AzdoService.GetTimelineAsync` returns
   a redacted timeline; internal parsers use a private raw accessor. `AzdoTimelineProjector.Project`
   redacts again idempotently, so previews, full records, file deliveries, and `viewId` derive from
   redacted text.
4. **Chunked text reads.** `hlx_read_evidence` UTF-8 text comes from
   `FileEvidenceDeliveryStore.Read`, which redacts with up to 2 KiB of preceding bytes as context
   (`SasSignatureRedactor.RedactChunk`). If a value starts in a chunk, that part becomes `REDACTED`.
   If a value continues from an earlier chunk, the remainder is dropped. Concatenated chunks
   therefore equal `Redact(whole)`. Offsets, `returnedBytes`, `sha256`, and base64 reads stay
   byte-for-byte.
5. **Out of scope (unchanged bytes):** `IAzdoApiClient`/`IHelixApiClient` implementations and
   caches (`CachingAzdoApiClient`, `CachingHelixApiClient`, `SqliteCacheStore`), snapshot
   export/collect artifact bytes, and download paths that write files (`helix_download`,
   `hlx logs` / `DownloadConsoleLogAsync`, `azdo_download_artifacts`,
   `azdo_download_test_attachments`). Structured Helix file-URL allowlist redaction is unchanged.
6. **Agent guidance.** The shared `MonitorGuidance` in `CiKnowledgeService` covers the overview,
   every repo profile, and the general guide. It tells agents to use `helix_logs(jobId, workItem)`
   or `azdo_evidence_plan` `suggestedFetches`, and never to pass monitor `Console:` URLs to
   `helix_download(url=...)`, curl, or a browser tool. Brief notes were added to the
   `azdo_log`, `azdo_search_log`, `helix_logs`, `helix_search`, `helix_download`, and
   `hlx_read_evidence` descriptions.

#### Known limits

- Percent-encoded key letters (for example `%73ig=`) and signature values longer than the 2 KiB
  chunk context are not recognized in free text.
- Test-result payloads (`azdo_test_results` error messages and stack traces, and
  `helix_parse_uploaded_trx` messages) are not log or issue text and were not changed. They are a
  candidate follow-up.

### 2026-12-02: Docs for log/issue text SAS `sig` redaction
**By:** Kane (docs; design approved by Larry Ewing)

- Docs describe text redaction as targeted: only the SAS `sig` value becomes `REDACTED`; the rest of the URL and other params stay. This is documented as complementing, not replacing, the structured Helix file-URL allowlist.
- Docs explicitly list byte-for-byte-unchanged surfaces: local cache, snapshot artifact bytes, download files (`helix_download`, `azdo_download_*`, `hlx logs` console-log temp file), `hlx_read_evidence` base64 and `hlx evidence read --output`.
- Threat model T-16 residuals: upstream monitor still emits signed URLs; raw AzDO log readers still see them; existing transcripts/caches/snapshots not rewritten; only `sig` is targeted.
- **Reconciled 2026-12-02:** `--raw-json` timeline issue text is redacted (via `AzdoService.GetTimelineAsync`); `hlx evidence read --output` copies the backing payload verbatim. `azdo_helix_jobs` messages/failed work items added to the redacted-surface list in README and threat model T-16. No TODO(reconcile) markers remain.

### 2026-12-02: Test contract for monitor console-URL `sig` redaction
**By:** Lambert (requested by Larry Ewing)
**Status:** Tests added; pending team review

`src/HelixTool.Tests/MonitorLogSignatureRedactionTests.cs` pins these behaviors through public and internal entry points only. It never calls the redactor helper by name:

- Returned text keeps everything except the `sig` value byte-for-byte, including line structure, CRLF, and non-secret URLs. Only key casing may differ.
- Search surfaces redact before matching. Searching for a signature fragment returns no match, and match line numbers equal the raw log's.
- A timeline preview clipped inside a signature, or an `hlx_read_evidence` chunk boundary inside one, must not expose any signature characters. Concatenated text chunks must equal the whole-text redaction.
- The cache layer, snapshot artifact bytes, eval replay of those bytes, file downloads, and `hlx_read_evidence` base64 stay raw.
- Every CI guide (overview, each repo profile, and the general guide) mentions `helix_logs`. Each also has a line that mentions console URLs together with `helix_download`.

Any later redaction work must keep these tests passing. Move redaction below the service/tool layer only with an explicit decision.
