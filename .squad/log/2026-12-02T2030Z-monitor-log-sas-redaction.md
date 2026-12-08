# 2026-12-02T2030Z — Monitor log SAS `sig` redaction

**Requested by:** Larry Ewing
**Agents:** Ripley (implementation), Lambert (tests), Kane (docs)

## Trigger

An `azdo_search_log` result copied an unredacted container read+list SAS from the arcade "Monitor Helix Jobs" log (`Console:` links) into an agent session transcript.

## Outcome

- **Ripley:** New `SasSignatureRedactor` replaces only the SAS `sig` value with `REDACTED` in all returned log and issue text (AzDO log/search/timeline/build analysis/helix jobs/evidence plan, Helix logs/search, `hlx_read_evidence` text with chunk-safe redaction). Search runs on redacted text; parsers read raw. `MonitorGuidance` steers agents to `helix_logs(jobId, workItem)`. Caches, snapshots, downloads, and base64 reads stay byte-for-byte. Full suite 3,029 passed / 9 skipped.
- **Lambert:** `MonitorLogSignatureRedactionTests.cs` (49 cases). 43 of 48 failed before the change. Full suite 3,030 passed / 9 skipped.
- **Kane:** README Security, cli-reference, and threat model T-16 updated; `--raw-json` TODO resolved.
- **Coordinator:** 312 related tests passed; `git diff --check` clean; no real-looking signatures in added lines.

## Decisions merged

- Helix security hardening remediation (older inbox item)
- Redact SAS signatures in returned log and issue text (Ripley)
- Docs for log/issue text SAS `sig` redaction (Kane)
- Test contract for monitor console-URL `sig` redaction (Lambert)

## Follow-ups

- Pending team review (Dallas gate).
- Candidate: redact test-result payloads (`azdo_test_results`, `helix_parse_uploaded_trx`).
- Known limits: percent-encoded key letters (`%73ig=`) and signatures longer than the 2 KiB chunk context.

Product code, tests, README, and docs remain intentionally uncommitted.
