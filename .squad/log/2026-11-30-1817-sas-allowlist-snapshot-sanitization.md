# 2026-11-30 — SAS allowlist + snapshot export URL sanitization (follow-up session)

**Coordinator:** Larry Ewing  
**Agents:** Ripley (implementation), Kane (documentation)  
**Start:** 2026-11-30T1817Z  
**Decision Date:** 2026-11-30 (coordinator merged decision D-15 from inbox)  

## Summary

Follow-up security hardening to extend Helix URL redaction with strict SAS metadata validation and snapshot export URL sanitization.

### Implementation (Ripley)

Refined URL sanitization across acquisition errors and cache metadata:

- **SAS metadata allowlist:** Preserve only strictly validated fields: `sv` (SignedVersion), `st` (SignedStart), `se` (SignedExpiry), `sr` (SignedResource), `sp` (SignedPermission), `spr` (SignedProtocol), `ss` (SignedService), `srt` (SignedResourceTypes). The `sig` (signature) value becomes `REDACTED`; all other query parameters dropped with `&REDACTED` indicator appended.
- **Userinfo + fragments:** Stripped from all URL types (file listings, file searches, work-item details).
- **Free-text error redaction:** Acquisition errors continue to remove query strings entirely (unchanged from prior cycle).
- **Snapshot export URL sanitization:** Applied to every absolute HTTP(S) URL with a query or fragment in exported cache metadata, including legacy cache entries and URLs without a literal `sig=` parameter. Source cache remains untouched. JSON escaping decoded and re-encoded during export to handle legacy escaped URLs.

**Test Results:**
- Focused redaction tests: 60 passed/0 failed
- Full suite before snapshot follow-up: 2964 passed/9 skipped
- Focused snapshot+redaction+download+MCP suite after: 295 passed/6 skipped
- Build: `DOTNET_ROLL_FORWARD=Major` (only .NET 11 runtime available)
- Validation: `git diff --check` clean

**Known Issue:** Test environment required DOTNET_ROLL_FORWARD override due to .NET 11 preview-only installation; not a source issue.

### Documentation (Kane)

Updated user-facing docs with SAS allowlist policy:

- **README.md:** Expanded URL redaction note with example showing preserved SAS fields, redacted sig, and dropped parameters with `&REDACTED` indicator.
- **docs/cli-reference.md:** Documented snapshot export URL sanitization behavior and example transformed URLs.
- **docs/threat-model-azdo-auth.md:** Refined T-16 (signed URL/SSRF) coverage with SAS metadata allowlist scope and snapshot export mitigation details.

**Verification:** All examples reconciled with Ripley's final behavior; policy scope clarified (snapshot export applies to all HTTP(S) URLs with queries/fragments, not just SAS).

## Durable Decision

**D-15: Preserve only validated SAS metadata in surfaced URLs**

Helix file URLs in CLI/MCP results must preserve only validated SAS fields (`sv,st,se,sr,sp,spr,ss,srt`); `sig` becomes `REDACTED`; all other parameters dropped with `&REDACTED` appended. Free-text error redaction removes queries entirely (unchanged). Snapshot export applies the same sanitizer to all absolute HTTP(S) URLs with query/fragment in exported cache metadata, including legacy entries; source cache untouched.

## Files Changed

**Core implementation:**
- src/HelixTool.Core/Acquisition/AcquisitionError.cs (SAS allowlist, format validation)
- src/HelixTool.Core/Cache/SnapshotExporter.cs (URL sanitization in export, JSON escape handling)

**Tests (updated):**
- AcquisitionRedactionRegressionTests.cs (SAS field preservation, non-SAS parameter dropping)
- SnapshotExportTests.cs (URL sanitization in exported metadata, legacy URL handling)
- HelixUploadedFileDownloadTests.cs (fresh-URL download with allowlist-only cached metadata)
- MCP tool tests (SAS metadata in file-list results)

**Documentation:**
- README.md (SAS allowlist example)
- docs/cli-reference.md (snapshot export sanitization)
- docs/threat-model-azdo-auth.md (T-16 refinement)

## Squad Records

- **Orchestration log entries:** 2026-11-30T1817-ripley-sas.md, 2026-11-30T1817-kane-sas.md
- **Decision merged:** D-15 appended to .squad/decisions.md (coordinator action completed)
- **Agent history updates:** .squad/agents/ripley/history.md, .squad/agents/kane/history.md (learnings, session summaries)

