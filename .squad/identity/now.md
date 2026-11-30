---
updated_at: 2026-11-30T11:22:47.921-06:00
focus_area: Redacting signed Helix file URLs
status: implementation_in_progress
investigation: Preventing token-bearing Helix URLs from appearing in outputs or persisted metadata while preserving downloads
---

# What We're Focused On

**Status:** Implementing the user-directed redaction of token-bearing Helix URLs.

**Requirement:** Replace URL query strings with a fixed marker in surfaced results and persisted cache metadata. Downloads may use original signed URLs internally.
