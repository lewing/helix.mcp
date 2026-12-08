# 2026-11-30 — HTTP MCP hardening + secret-leak fixes (session summary)

**Coordinator:** Larry Ewing  
**Agents:** security-review (audit), Ripley (implementation), Kane (documentation)  
**Start:** 2026-11-30T1130Z  
**Decision Date:** 2026-11-30 (user approved hardening approach)  

## Summary

Three-agent hardening cycle to address HTTP MCP security findings and redact Helix signed URLs.

### Security Audit (security-review)

Performed full secret-leak audit of HTTP MCP, snapshot export, Helix URL handling, and cache permissions.

**Findings:**
1. **MEDIUM: DNS rebinding (HTTP MCP)** — no default Host/Origin validation, server-credential fallback to unauthenticated requests
2. **LOW: Signed URLs (snapshot export)** — legacy cache metadata contains unredacted SAS tokens in export
3. **LOW: SSRF (helix_download)** — no host allowlist for redirect targets
4. **LOW: Cache permissions (Unix)** — directories 0755 instead of 0700, cache.db world-readable
5. **LOW: Exception messages** — unredacted URLs in diagnostics

**User Decision:** Harden HTTP mode (keep running); fix findings #1–#4; document threat model updates.

### Implementation (Ripley)

Implemented comprehensive HTTP hardening and URL redaction across all layers:

- **HTTP MCP security:** Host allowlist (HLX_ALLOWED_HOSTS), Origin allowlist (HLX_ALLOWED_ORIGINS), startup guard for non-loopback without HLX_API_KEY, constant-time key comparison
- **Credential gating:** HELIX_ACCESS_TOKEN and AzDO server credentials only for API-key-authenticated requests
- **Helix URL redaction:** Query strings replaced with `?REDACTED` in cache metadata and all outputs; fresh signed URLs fetched for downloads only
- **Download allowlist:** https only; helix.dot.net and *.blob.core.windows.net; per-hop redirect validation (≤5 hops)
- **Snapshot export scrubbing:** Sanitize URLs in exported copy; cache dirs 0700, cache.db 0600
- **In-memory link cache:** Fresh signed URLs cached per client with TTL, retried on 401/403/404/410

**Test Results:** 2953 passed, 9 skipped, 0 failed

**Known Issue:** NuGet restore in repo required session-local config (nuget.org blocked); repo NuGet.config unchanged.

### Documentation (Kane)

Reconciled user-facing docs with final implementation:

- **README.md:** Updated HTTP authentication paragraph, container security note, Security section with hardening summary
- **docs/cli-reference.md:** Documented HLX_ALLOWED_HOSTS, HLX_ALLOWED_ORIGINS, HLX_API_KEY; clarified download flag behavior with https+allowlist
- **docs/threat-model-azdo-auth.md:** Added T-15 (DNS rebinding) and T-16 (signed URL/SSRF); updated surface table and threat-mitigation references

**Verification:** All environment variables, behavior, and status codes match implementation; Dockerfile confirmed to run stdio only (unaffected by startup guard).

## Durable Decisions

**D-13: Redact signed Helix URLs** — File-list URLs and cached file metadata must have query strings replaced with `?REDACTED` marker; downloads fetch fresh signed URLs internally only for transport; invalid job-ID errors must not echo caller input.

**D-14: HTTP MCP hardening** — Loopback-only unless HLX_API_KEY; Host/Origin allowlists; constant-time key compare; server-credential fallback only for authenticated requests; helix_download https+allowlist; cache permissions 0700/0600; snapshot export URL scrubbing.

## Files Changed

**Core implementation:**
- src/HelixTool.Core/Cache/CacheMetadataRedaction.cs (new)
- src/HelixTool.Mcp/McpHttpSecurity.cs (new)
- src/HelixTool.Mcp/ApiKeyGatedAzdoTokenAccessor.cs (new)
- src/HelixTool.Core/Helix/HelixService.cs
- src/HelixTool.Core/Helix/CachingHelixApiClient.cs
- src/HelixTool.Core/Helix/HelixIdResolver.cs
- src/HelixTool.Core/Acquisition/AcquisitionError.cs
- src/HelixTool.Core/Cache/SnapshotExporter.cs
- src/HelixTool.Core/Cache/SqliteCacheStore.cs
- src/HelixTool.Mcp/ApiKeyMiddleware.cs
- src/HelixTool.Mcp/HttpContextHelixTokenAccessor.cs
- src/HelixTool.Mcp/Program.cs
- src/HelixTool/Program.cs (CLI download)

**Tests (new + updated):**
- src/HelixTool.Tests/AcquisitionRedactionRegressionTests.cs
- src/HelixTool.Tests/ApiKeyMiddlewareTests.cs
- src/HelixTool.Tests/McpHttpSecurityTests.cs (new)
- src/HelixTool.Tests/Helix/HelixIdResolverTests.cs
- src/HelixTool.Tests/Helix/HelixMcpToolsTests.cs
- src/HelixTool.Tests/Helix/HelixUploadedFileDownloadTests.cs
- src/HelixTool.Tests/HttpContextHelixTokenAccessorTests.cs
- src/HelixTool.Tests/SecurityValidationTests.cs
- src/HelixTool.Tests/SnapshotExportTests.cs
- src/HelixTool.Tests/SqliteCacheStoreTests.cs

**Documentation:**
- README.md
- docs/cli-reference.md
- docs/threat-model-azdo-auth.md

## Squad Records

- **Orchestration log entries:** 2026-11-30T1130-security-review.md, 2026-11-30T1130-ripley.md, 2026-11-30T1130-kane.md
- **Agent history updates:** .squad/agents/ripley/history.md, .squad/agents/kane/history.md (learnings, session summaries)
- **Decisions merged:** D-13, D-14 appended to .squad/decisions.md (2026-11-30 session entry)

