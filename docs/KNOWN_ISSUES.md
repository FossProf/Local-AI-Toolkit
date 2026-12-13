# Known Issues - LocalAI Toolkit

## S12.2 verification limitations
- Desktop launch and qwen2.5:7b workflow evidence remain environment-dependent and are reported separately from deterministic host-path guarantees.
- Successful model inference does not imply a current application proposal; publication requires current identity, source revision, cancellation, validation, and deserialization checks.
- Exceptional navigation recovery remains limited: an unexpected partial replacement failure is surfaced for explicit reinitialization rather than presented as automatic rollback.
- S11 structured follow-up debt remains documented for explicit timeout, array item/length, and response numeric-precision boundary review coverage.
- S12 user acceptance did not test cancellation recovery, restart restoration, shutdown during inference, or Standalone regression. Overall AI output quality was not assessed.

## S16 execution boundaries
- Controlled execution is host-owned and in-process. S17 adds opt-in audit persistence. Execution, approval, and replay authority still have process-local lifetimes. A noncooperative handler can retain the coordinator until it returns.
- `ToolExecutionCoordinator` uses a bounded in-memory replay set and one active operation per coordinator. A noncooperative handler can retain that coordinator's admission until it returns; hosts must provide cancellation-aware handlers and own handler resources.
- Output-schema validation occurs after handler output is received and does not establish factual or semantic correctness. Structured validator limitations documented for S11 remain applicable.

## S16.1 lifecycle boundaries
- Authorization and replay state are process-local host state. Hosts must share one `ToolExecutionAuthority` across coordinators that represent one execution environment; separate authorities intentionally define separate replay lifetimes.
- A noncooperative handler can retain coordinator admission until it actually returns. Core does not abort arbitrary handler code or dispose host-owned handlers; cancellation-aware handlers remain a host responsibility.
- Deadline verification uses the runtime timer for production execution. Deterministic tests use controlled cancellation-aware synthetic handlers; no live provider or desktop verification is part of S16.1.

## S16.2 admission boundary
- A single `ToolExecutionAuthority` must be shared by all coordinators representing one host. Creating separate authorities intentionally creates separate replay lifetimes; host composition is responsible for selecting the boundary.
- The shared admission gate serializes participating in-process registry, handler, authorization, and approval mutations. The S17 audit store records evidence without restoring replay authority.

## S17 audit boundaries

- SQLite and handler side effects have separate commit boundaries. A missing terminal event can represent a crash before invocation, during execution, or after side effects. Recovery records interruption with uncertain side effects.
- Hosts must drain audited executions before disposing the borrowed store. The audit table is local, unencrypted at rest, and has no automatic deletion.
- The authority's audit deadline is cooperative. A store that ignores cancellation can keep an attempt open beyond the deadline. Exact-record reconciliation can confirm an ambiguous commit, and interruption recovery can close the attempt first.
- Residual evidence-validation debt includes validating the consistency of legacy and manually altered audit history across events. Current materialization checks individual event evidence, and new appends check attempt identity and ordering.
- Residual audit failure classification debt includes distinguishing conflicts, pre-deadline store cancellation, and other persistence failures within the current `Failed` outcome. `TimedOut` can still describe an ambiguous commit. S18.1 carries this debt forward without changing audit behavior.
- The S16.5.1 baseline had 693 warnings per configuration. Analyzer and style warning debt remains outside S17. See [testing](TESTING.md#s17-persistent-audit-verification) for the current counts.

## KI-001 - .NET 10 SDK not installed system-wide (environment)
- **Observed:** 2026-12-07
- **Severity:** Medium (environment)
- **Description:** Machine has .NET SDKs 9.0.306/9.0.321 and .NET 10 runtimes installed, but no .NET 10 SDK. `global.json` pins `10.0.100`.
- **Impact:** System `dotnet` cannot build this solution without the pinned SDK. A local SDK was installed to `.dotnet/` (gitignored) as a workaround.
- **Resolution:** Install .NET 10 SDK system-wide, or use `.\.dotnet\dotnet.exe` from the repo root.

## KI-002 - WPF shell runtime launch not verified (RESOLVED)
- **Observed:** 2026-12-07
- **Resolved:** 2026-12-07
- **Description:** `LocalAI.Standalone` and `LocalAI.SampleHost` were built but not runtime-verified in the agent session.
- **Resolution:** User manually confirmed both WPF shells launch on desktop (S0.1 external review / pre-S1).

## KI-003 - Cold unload verification can be unverified (limitation)
- **Observed:** 2026-12-08 (S2.2/S3)
- **Severity:** Low (evidence limitation)
- **Description:** Cold residency verification uses Ollama `/api/ps` best-effort evidence. A model may remain listed after unload request, producing `unverified` cold evidence even when inference still completes.
- **Impact:** Cold comparisons require explicit per-run observed residency evidence; unverified cold reps must not be counted as verified-cold.
- **Resolution/mitigation:** Keep per-measured-run residency observation and observed-state-separated aggregates (S2.2). Do not claim verified-cold without explicit evidence.

## KI-004 - Streaming reasoning live path not exercised by baseline model (limitation)
- **Observed:** 2026-12-08 (S4); re-observed 2026-12-09 (S4.1)
- **Severity:** Low (evidence limitation)
- **Description:** S4/S4.1 live verification used the baseline `qwen2.5:7b`, which did not emit reasoning/thinking stream fragments. The reasoning-delta path (`ChatStreamDelta.Reasoning` -> `ConversationDelta.Reasoning`, time-to-first reasoning) is covered by deterministic fake-provider/Ollama record tests but was not observed live.
- **Impact:** Live evidence does not confirm reasoning separation with a reasoning-capable model.
- **Resolution/mitigation:** Optionally verify with a reasoning-capable installed model in a later authorized slice; keep the deterministic coverage as the primary evidence. Server-side Ollama cancellation is likewise not claimed beyond client/transport cancellation.

## KI-005 - SQLite conversation database is not encrypted at rest (limitation)
- **Observed:** 2026-12-09 (S5)
- **Severity:** Low/Medium (deployment-dependent)
- **Description:** S5 stores conversations in a local SQLite database. The database and WAL/SHM files are protected by the local OS account/filesystem, not by application-level encryption.
- **Impact:** Anyone with access to the database files may read persisted prompts and responses. Deleting rows or files does not guarantee secure forensic erasure on all storage media.
- **Resolution/mitigation:** Keep database files outside Git/backups unless approved; restrict local filesystem access; document the limitation. Encryption-at-rest, key management, retention/erasure policy, and any synchronization are deferred to a future authorized slice.

## KI-006 - Full solution build blocked by restricted Windows SDK metadata access (RESOLVED)
- **Observed:** 2026-12-09 (S6.1)
- **Resolved:** 2026-12-09 (S6.2)
- **Description:** Un-elevated solution builds failed with `MSB4184` while `ToolLocationHelper.GetPlatformSDKDisplayName(Windows, 7.0)` accessed `C:\Users\AnthonyWintergerst\AppData\Local\Microsoft SDKs`.
- **Resolution:** Approved elevated execution completed restore and Debug/Release solution builds successfully. No filesystem permissions, security controls, or SDK targets were changed.

## KI-007 - WPF manual/live verification (RESOLVED for developer gate)
- **Observed:** 2026-12-09 (S7/S7.1)
- **Resolved:** 2026-12-09 (S7.1 developer verification)
- **Description:** The initial executable failure was an unhandled `XamlParseException` caused by copied Ollama defaults with zero timeout values. Both hosts now construct complete validated options and expose interactive windows.
- **Evidence:** Standalone and SampleHost windows were observed. Standalone completed a streaming exact-response check, cancellation showed `Incomplete — cancelled`, and a subsequent request completed. User acceptance remains external review.

## KI-008 - Profile management UI is deferred
- **Observed:** 2026-12-09 (S7.1)
- **Severity:** Low (scope)
- **Description:** S7.1 exposes selection for host-supplied profiles, but profile CRUD/import/export management is outside the reusable control and deferred to S8.

## KI-009 - Unavailable-runtime WPF check not automated
- **Observed:** 2026-12-09 (S7.1)
- **Severity:** Low (evidence limitation)
- **Description:** Provider failure classification remains covered by deterministic tests. The desktop session did not stop the user's Ollama service to force an unavailable-runtime interaction; that check is reported as unavailable rather than passed.
- **KI-010: Persistent history restoration remains unverified in S7.2 user acceptance**
  - **Observed:** 2026-12-09 (S7.2)
  - **Status:** Open evidence limitation
  - **Description:** The user acceptance run passed 10/11 items with no failed items, but persistent history restoration was not verified. This is a verification gap, not a claim that restoration is broken. Saved conversation browsing remains S8 scope.
- **KI-011: Full S8 live management workflow remains unexecuted**
  - **Observed:** 2026-12-09 (S8)
  - **Severity:** Medium (verification limitation)
  - **Description:** The rebuilt Standalone shell was launched and visually inspected, including conversation, profile, and settings surfaces, and closed cleanly. The complete live sequence of creating two conversations, switching both histories, editing two profiles, and running distinct profile inference was not executed in this slice. Deterministic persistence/profile coverage remains green.
  - **Status:** Open pending external/user acceptance.

## KI-012 - S8.1 full management workflow evidence pending
- **Observed:** 2026-12-09 (S8.1)
- **Severity:** Medium (verification limitation)
- **Description:** The user independently confirmed the basic S8.1 path: the application opens, saved conversations are displayed, and it closes normally. The complete isolated sequence covering two conversations, two profiles, restart restoration, cancellation recovery, mutations, and the inspection-report request remains unverified.
- **Status:** Open for full management workflow evidence; basic launch gap resolved by user verification.

## KI-013 - S8.3.1 external acceptance recorded
- **Observed:** 2026-12-09 (S8.3)
- **Severity:** Process/verification gate
- **Description:** Shared host/chat operation coordination was externally accepted after controlled deterministic verification.
- **Status:** Resolved.

## KI-014 - S8.4 full management workflow remains unverified
- **Observed:** 2026-12-10 (S8.4)
- **Severity:** Verification limitation
- **Description:** Release Standalone and SampleHost launch/close and a fresh qwen2.5:7b request were observed. The complete isolated workflow covering two-conversation switching/restart, two-profile edit snapshots, settings restart, cancellation recovery, and rename/delete was not rerun end-to-end.
- **Status:** Open pending user acceptance; no deterministic failure is currently known.

## KI-015 - S8.5 settings persistence not retested
- **Observed:** 2026-12-10 (S8.5)
- **Severity:** Low (verification limitation)
- **Description:** Cancellation/recovery and persistent restored-context behavior were verified, but the S8 settings persistence workflow was not rerun during S8.5. Existing deterministic settings coverage and S8.4 evidence remain retained.
- **Status:** Open pending external/user verification; no new settings defect is known.

## KI-016 - S8.6 desktop settings workflow not rerun
- **Observed:** 2026-12-10 (S8.6)
- **Severity:** Low (verification limitation)
- **Description:** Deterministic isolated settings coverage remains green, but the desktop save/restart workflow was not rerun during S8.6. This is an evidence limitation, not a known settings failure.
- **Status:** Open pending external/user verification.

## KI-017 - S8.6.1 un-elevated Windows SDK metadata access
- **Observed:** 2026-12-10 (S8.6.1)
- **Severity:** Low (environment limitation)
- **Description:** Un-elevated solution build/restore can fail with `MSB4184` when the SDK probes `C:\Users\AnthonyWintergerst\AppData\Local\Microsoft SDKs`. Approved elevated restore/build/test verification succeeds; no permissions, security controls, or SDK targets were changed.
- **Status:** Open as an environment limitation.

## KI-018 - S9 context budget and trust limitations

- **Observed:** 2026-12-10 (S9)
- **Severity:** Design limitation
- **Description:** Host context uses a deterministic character budget; Core makes no exact token-count claim. Context is explicitly untrusted reference data, so injection resistance is not implied. Context is not retrieved implicitly and is not persisted.
- **Status:** Documented; broader token-aware budgeting, retrieval, and prompt-injection defenses remain out of scope.

## KI-019 - S9.1 live raw prompt capture limitation

- **Observed:** 2026-12-10 (S9.1)
- **Severity:** Verification limitation
- **Description:** Release SampleHost completed synthetic HOST_ALPHA and HOST_BETA marker checks, but the GUI does not expose raw `ChatRequest` arrays. Exact request composition is covered by deterministic request-capture tests; live evidence records the exact displayed/submitted prompts and outputs.
- **Status:** Open pending external/manual verification; deterministic request-composition evidence is complete.

## KI-020 - S10 headless output semantics remain unstructured

- **Observed:** 2026-12-10 (S10)
- **Severity:** Scope limitation
- **Description:** Headless execution returns provider text, separate reasoning, completion outcome, usage, timing, and typed failure data. It does not validate schemas or guarantee factual/semantic quality.
- **Status:** Historical S10 limitation addressed by S11 structured validation. S10.1 live extraction quality passed for the authorized synthetic input, but this does not establish general factual or semantic quality.

## KI-021 - S11 structured dialect and semantic limits

- **Observed:** S11 implementation.
- **Description:** Structured execution validates complete JSON against a bounded local JSON Schema 2020-12 subset. `$ref`, external retrieval, unsupported keywords, and oversized payloads are rejected. Schema validity does not establish factual or semantic correctness.
- **Status:** Documented; pending external review.

## S13 tool execution boundary

- **Status:** Intentional scope boundary; pending external review.
- **Description:** S13 defines provider-neutral tool metadata, invocation/result correlation, validated arguments, and a host-owned registry. Registration and risk classification do not authorize execution. There is no dispatcher, model-directed calling, permission enforcement, approval workflow, handler discovery, filesystem/process operation, or audit integration; these remain unauthorized future slices.
- **S13.1 note:** Registration identity is available for future admission checks, but no execution dispatcher exists in this slice. Output-schema enforcement, permissions, approval, and handler lifecycle remain deferred by scope.

## S14 permission boundary

- **Status:** Implemented; pending external review.
- **Description:** Permission decisions are immutable point-in-time host-policy results. Future execution must recheck current registration, exact scope, and permission at admission. S14 does not implement approval, execution, model tool calling, policy management UI, or audit logging. `ToolErrorCode.InvalidRequest` remains reserved for future request-construction failures.
- **S14.1 verification:** The earlier WPF test-host hang was intermittent and did not reproduce under bounded blame-hang diagnostics; 57/57 WPF tests completed. No persistent test defect is currently known.

## S15 approval boundary

- **Status:** Implemented; pending external review.
- **Description:** Approval is an in-process host-owned lifecycle only. It does not execute tools, expose resolution to model discovery, persist approvals, provide UI, or implement atomic single-use execution consumption. Future admission must recheck current registration, policy, trusted scope, and exact invocation before execution.
- **S15.1 note:** Approved snapshots preserve their historical resolution after expiry, but admission eligibility ends at `ExpiresAt`. Terminal records are bounded and removable in memory; no persistent audit retention exists. Duplicate active requests are rejected by exact invocation fingerprint, registration, policy, and scope identity.
- **S15.2 note:** Retention capacity is an in-memory bound. Creation evicts only inactive records needed for capacity and rejects when all retained records are active; execution consumption/replay protection remains deferred.

## KI-024 - S12 host workflow live verification

- **Observed:** S12 implementation.
- **Severity:** Verification limitation
- **Description:** The independent SampleHost workflow and deterministic public-path composition tests are implemented. A fresh desktop launch, live qwen2.5:7b structured review, restart restoration, cancellation, and shutdown workflow were not executed in this slice; prior live evidence is not reused as S12 evidence.
- **Status:** Open pending external/manual verification.

## KI-023 - S11.2 service-level cleanup diagnostic correlation

- **Observed:** S11.2 implementation.
- **Severity:** Hardening limitation
- **Description:** `HeadlessAiService.LastStreamCleanupFailure` exposes the most recent abandoned-stream cleanup exception at service scope. It is diagnostic evidence, not a request-correlated result and may be overwritten by a later stream; request-correlated cleanup evidence remains deferred.
- **Status:** Documented; pending external review.

## KI-022 - S11.1 restricted structured validation

- **Observed:** S11.1 implementation.
- **Severity:** Scope limitation
- **Description:** Structured validation intentionally supports only the documented primitive/object/array subset. Numeric values are bounded by `decimal`; validation limits apply after complete provider receipt and do not replace provider transport limits. Schema validity does not establish factual or semantic correctness.
- **Status:** Documented; pending external review.
# S12.1 verification limitations

- Desktop SampleHost/Standalone launch and qwen2.5:7b project-review observations are not claimed for this slice unless executed in the approved desktop environment. The deterministic host-path evidence is authoritative for composition and lifecycle behavior; model semantic quality remains a separate live concern.
- SampleHost source revisions, pending/accepted review workflow state, and active project selection are session-only. Persistent conversations and profile snapshots remain durable; the host does not provide a saved project-management browser or secure erasure of previously generated content.
