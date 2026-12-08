# Dallas — History (Condensed)

## Executive Summary

**Role:** Decision lead on MCP schema reduction, parameter aliasing, parameter plumbing, strict-mode architecture, and merge-gate reviews.

**Current Focus:** v0.11.0 release cycle: helix-aware evidence plan (#153), CLI paging (#154), collector (#155), post-merge findings (#156/#157), and pre-release hardening. All blockers (R1/R2/R3) resolved and shipped v0.11.0 (e713995, NuGet + container).

## Durable Decision Principles

- Reframe issue titles into root-cause defect bundles before assigning implementation; tracking a task is not enough if its cutoff/time semantics remain wrong.
- Make minimal-public-impact requirements mechanically checkable with exact file boundaries.
- Prefer narrow enumerated exception handling over prose rules like "avoid broad swallowing."
- Ban race-outcome assertions; tests should prove deterministic end-state and observable contracts.
- Treat changed SDK defaults as silent diffs: force important defaults into source and guard with tests.
- Verify agent-reported release metadata and claimed platform constraints against primary sources or repo greps.
- Evidence-driven scope amendments are valid when red/green tests disprove an architectural assumption.

## Standing Architecture Context

- Stable folders: `src/HelixTool.Core/{Helix,AzDO,Cache}/` and `src/HelixTool.Mcp.Tools/{Helix,AzDO}/`.
- Keep business logic in services, MCP tools thin, and caching/offline behavior behind decorators.
- AzDO/Helix API clients should maintain strict input validation, cache isolation by auth context, and explicit auth failure surfacing.

## Learnings (Summary)

**Helix-aware evidence plan:** `entries[]` artifact-only; represent parsed monitor failures in additive `helixFailures[]` to avoid weakening `status`/`candidates[]` invariants. Timeline issues contain enough arcade monitor evidence without Helix API calls. Monitor detection parse-first; deterministic CI collection needs stable `incompleteDetails[].code`, explicit truncation totals/pages, and Helix fetch coordinates so parse gaps fail closed.

**Acquisition error contract:** MCP 2.2.0 needs `CallToolFilter` for structured errors. Treat provider acquisition and collection policy as separate layers. Empty success only valid after successful provider shape (`value: []`, empty HTTP-200 log, zero matches). Preserve exit 2 for produced-but-incomplete output; use exit 1 + JSON envelope for hard acquisition failures.

**Paging completeness:** Later pages with fewer rows than total must fail closed, not claim completeness. Regression tests should not encode "last page complete" unless `limit >= total`. Completeness is about full selected-failure evidence, not whether more rows exist after current offset.

**Snapshot misses and negative replay:** True eval/offline cache misses need distinct `not_in_snapshot` kind (keep `provider=cache`, let scripts inspect `error.kind`). Negative snapshot replay preserves original provider failure + adds `source="snapshot"`, `replayed=true`, `recordedAt`. Only `not_found`, `access_denied`, and `invalid_response` recordable. Schema v2 adds `cache_acquisition_errors`; v1 snapshots valid with warning.

**Collector design:** Manifest records every fetch/skipped/failure with `AcquisitionError` shape, retry count, paging, bytes/hash, completeness semantics. Keep MCP capped in v1; deterministic completeness in CLI collection. `hlx collect azdo-build` populates live cache + optionally exports snapshot.

**Lockout protocol:** When lead rejects commit and locks out author, different agent must revise. AzDO empty-log ambiguity: empty body + absent logId = `not_found`; empty body + logId present = success. Validate in `AzdoService` (service layer), not `AzdoApiClient` (provider layer), not cached until proven.

## Recent Sessions (Most Recent ~5)

## 2026-11-17 — stdio MCP stored-credential auth review
- REJECT (1 must-fix): `GIT_TERMINAL_PROMPT=0` doesn't stop GCM GUI dialogs; add `GCM_INTERACTIVE=never` on `git credential fill` (GitCredentialStore.cs:78-80). Owner Ash (Ripley locked out). Suite 2908/9/0.
- Local `main` ref in this worktree is stale (v0.9.1); diff against origin/main.
- Helix cache in CLI/stdio is never token-partitioned (CacheRootHash null → public); only HTTP MCP partitions by token hash. stdio now matches CLI.
- Token resolution in stdio MCP is once-per-process (Lazy<HelixApiClient>); `hlx login` needs MCP restart. Accepted, not a regression.
- Child processes in stdio MCP must redirect stdin AND stdout — inheriting either corrupts the JSON-RPC transport. Both stores do.

### 2026-11-17 — stdio MCP stored-credential auth: fix + re-review
- Applied must-fix myself (lewing-approved): `GCM_INTERACTIVE=never` alongside `GIT_TERMINAL_PROMPT=0`, `fill` only. Approve/reject untouched (login should still be able to prompt).
- No cheap seam to observe GitCredentialStore's child env: it builds its own ProcessStartInfo; `IProcessRunner` (used by MacKeychainCredentialStore) takes no env. Routing git through IProcessRunner + env param would enable a test later — not worth it for one env var.
- Kane's doc updates (README token chain, MCP config, HTTP MCP note, llms-txt auth line) verified accurate against code. Suite 2908/9/0. APPROVE.

### 2026-12-02 — Team update (Scribe): log/issue text SAS `sig` redaction awaiting review
- Ripley added `SasSignatureRedactor` (targeted `sig`-only) at the service/output layer for all returned log/issue text; search runs on redacted text, parsers on raw; caches/snapshots/downloads/base64 stay byte-for-byte. Lambert's `MonitorLogSignatureRedactionTests` (49 cases) pins that boundary and says moving redaction below the service/tool layer needs an explicit decision. Full suite 3,030 passed / 9 skipped. Also pending: the 2026-12-02 Helix security hardening remediation (no-auto-redirect `HelixUrlDownload` client, SAS `sp` filtering, Unix snapshot modes). Both are uncommitted and marked "pending team review" in decisions.md.
