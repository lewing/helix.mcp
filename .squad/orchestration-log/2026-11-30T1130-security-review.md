# 2026-11-30T1130Z — HTTP MCP security hardening + secret-leak audit

| Field | Value |
|-------|-------|
| **Agent routed** | security-review (Read-only audit) |
| **Why chosen** | Full secret-leak audit requested; `/security-review` mandatory invoke |
| **Mode** | sync |
| **Why this mode** | Findings require user decision on hardening approach (harden vs. remove HTTP) before implementation |
| **Files authorized to read** | src/HelixTool.Mcp/* (HTTP MCP implementation), src/HelixTool.Core/Cache/* (snapshot export), src/HelixTool.Core/Helix/* (Helix URL handling) |
| **File(s) agent must produce** | Findings and remediation roadmap (oral report to user, logged in .squad/decisions/inbox) |
| **Outcome** | Completed; 1 MEDIUM (HTTP MCP DNS rebinding: no default auth/Host/Origin checks, server-credential fallback) + LOWs (legacy signed URLs in snapshot export, helix_download SSRF, cache dirs not 0700, unredacted exception messages). User chose to harden HTTP mode and fix findings #1–#4. Decision merged to decisions.md on 2026-11-30. |

