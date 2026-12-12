# Handoff - LocalAI Toolkit

Entry point for a fresh agent session. Read this first, then load only the docs relevant to the current slice. This file is a pointer and status snapshot, not a duplicate of architecture/history (see `docs/ARCHITECTURE.md`, `docs/CHANGELOG.md`, `docs/DECISIONS.md`).

## Latest accepted baseline
- S8.6.1: **Externally accepted**. Final S8 user acceptance was 9/9 passed; deterministic baseline was 220 tests.
- S9/S9.1: **Externally accepted** (S9.1 baseline commit `b782da8`, `fix: enforce host context integrity`).
- S0/S0.1/S1/S1.1/S2/S2.1/S2.2/S3/S3.1: **externally accepted** (S3.1 baseline commit `c3e4af6`, `fix: resolve S3 provider reliability review findings`).
- S4/S4.1: **externally accepted** (S4.1 baseline commit `5f4cfb4`, `fix: resolve S4 streaming lifecycle review findings`).
- S5/S5.1/S5.2: **externally accepted** (S5.2 baseline commit `dc76735`, `fix: resolve remaining persistence consistency races`).
- S8.2: **externally accepted** (commit `8f4b7e4`, `fix: close core conversation lifecycle debt`). S8/S8.1/S8.3/S8.4/S8.5/S8.6/S8.6.1 are now externally accepted.
- S4.1 deterministic tests: 132 passed / 0 failed (Core 35, Ollama 82 `Category!=Live`, Benchmarks 15).
- Baseline runtime: Ollama `0.40.21`, loopback `http://127.0.0.1:11434`, default model `qwen2.5:7b`, `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, instance concurrency 1, inference deadline 600s, health deadline 10s.

## Current authorized slice
- **S16.4 - Execution finalization and cancellation integrity.**
- **Status:** Implemented; **pending external review** (no self-approval).
- Scope: approval consumption boundary separation and deterministic execution finalization layered on S16.3.2. Mandatory trusted authority, shared admission gate, immutable handler identity, replay commit, single-use approval consumption, and composition synchronization remain preserved. No model-directed calling, execution UI, provider/storage integration, filesystem/process capability, or S16.5/S17 work.

## Immediate objectives
1. External review of S16.4; do not start S16.5 or S17.
2. Keep `LocalAI.Core` provider/UI/storage-independent; Storage may reference Core only.
3. Preserve non-streaming `IChatProvider`/benchmark behavior and prior live baseline evidence.

## Relevant source locations
- Persistence contracts: `src/LocalAI.Core/Persistence/` (`IConversationStore`, `CreateConversationRequest`, `ConversationRecord`, `ConversationSummary`, `ConversationTurnRecord`, store exceptions).
- Persistent conversation integration: `src/LocalAI.Core/Conversation/ChatConversation.cs`, `ConversationTurnOutcome.cs`.
- SQLite storage: `src/LocalAI.Storage/` (`SqliteConversationStore`, `ConversationContext`, options, design-time factory, migrations).
- Storage tests: `tests/LocalAI.Storage.Tests/SqliteConversationStoreTests.cs`.
- Streaming/conversation source/tests: `src/LocalAI.Core/Conversation/`, `src/LocalAI.Providers.Ollama/OllamaChatProvider.cs`, `tests/LocalAI.Core.Tests/`, `tests/LocalAI.Providers.Ollama.Tests/`.
- Benchmark harness (unchanged semantics): `tools/LocalAI.Benchmarks/`, `tests/LocalAI.Benchmarks.Tests/`.

## Architecture constraints
- `LocalAI.Core`: provider-, UI-, and storage-independent; no EF Core/SQLite/provider/application-specific logic.
- `LocalAI.Core.Tools`: provider/UI/storage-independent tool contracts and host-owned registry; reuses the existing structured-schema validator and has no execution or host-service dependencies.
- `LocalAI.Storage`: local persistence implementation; references `LocalAI.Core` only.
- `LocalAI.Providers.*`: implement Core abstractions; provider/client specifics stay here.
- `LocalAI.Chat.Wpf`: Core-only dependency; UI concerns only.
- Hosts compose; reusable libraries never reference hosts.
- No paid/cloud dependencies; no secrets/artifacts in Git; loopback-only enforcement and no-redirect/no-proxy controls remain in force.

## S4/S4.1 semantics snapshot
- `IStreamingChatProvider : IChatProvider` adds `StreamChatAsync`; iterators combine method and enumerator cancellation tokens. Provider resources are released before conversation finalization/terminal publication; cleanup failures cannot commit.
- Conversation commits the user message at turn start and the assistant message only on `Completed` inside the turn-version/cancellation boundary. `Cancel()` cancels only the active turn and preserves history; late `Reset()`/`Cancel()` prevents a successful commit.
- Failed/length-limited/cancelled/error turns keep the user message and partial output without promoting it to committed history.

## S5 persistence semantics snapshot
- Default database: `%LOCALAPPDATA%\LocalAI Toolkit\conversations.db`; `SqliteConversationStoreOptions.DatabasePath` allows an explicit path.
- EF Core SQLite `10.0.16`; migrations are applied by `InitializeAsync`; no automatic reset or destructive fallback. Database schema has conversations and ordered turns, cascading delete, unique `(ConversationId, Sequence)`, and a filtered unique index for one active turn.
- Persisted conversation metadata: title, model, system instruction, request options, UTC created/updated timestamps. Turns store user input, outcome, committed assistant content, partial content/reasoning, model/status/finish/usage/timing/client metrics, typed error, and UTC timestamps.
- Persistent `ChatConversation.CreateAsync`/`RestoreAsync` call store initialization and reconstruct ordered history from all user messages plus committed assistant messages only.
- User input is persisted at turn start before provider execution. Assistant content is promoted only if DB finalization succeeds; finalization failure returns `PersistenceFailed` without adding assistant history. Cancel/failure preserves evidence.
- `InitializeAsync` recovers unfinished turns as `Interrupted` before normal use. Persistent sync `Reset()` is rejected; use `ResetAsync()`. Sync `Cancel()` remains supported.
- Store ownership is exclusive for the database lifetime through a sidecar lock, so initialization recovers only turns abandoned by a released owner. Recovery updates completion/conversation timestamps and revisions. Begin/finalize/reset are revision-checked transaction boundaries; early stream disposal finalizes cancelled evidence with partial content, and failed finalization requires explicit recovery. Reset/delete protect active turns.
- Conversation/store disposal rejects new operations, coordinates cancellation, and defers synchronization/resource disposal until active operations drain. Persistent configuration comes from storage; stale restored instances cannot submit outdated history. SQLite busy/locked errors are concurrency conflicts, while constraint/transaction failures are storage failures.
- Each persistent conversation has a turn-owner identity; restore/recovery cannot interrupt another live instance's turn when sharing a store. Store begin/finalize/reset/delete/recovery mutations are serialized. Successful DB finalization is authoritative; later reset is separate and cannot downgrade its returned result. Dual abandonment persistence failure enters `PersistenceFaulted` with `PersistenceError` and requires explicit recovery. CTS publication is coordinated with disposal admission.
- S8.2 closure: `FinalizeTurn` publishes the committed assistant, revision, active-turn release, and `Idle` state under one conversation commit boundary after successful persistence. If disposal overlaps a faulted finalization, cleanup releases only the exact disposed owner marker; persisted evidence remains recoverable and live owners are protected. Failed or cancelled reset does not publish an uncommitted memory mutation.
- S8.3 coordination: reusable chat admission rejects conflicting operations, standalone management rejects mutations while the active chat is busy, replacement selection is published after chat preparation, and deletion persists before active-chat disposal. Profile refresh does not create or mutate the active conversation snapshot.
- S8.3.1 coordination: `src/LocalAI.Chat.Wpf/OperationCoordinator.cs` is the single atomic, nonqueued lease owner for each composed host/chat environment. Standalone MainWindow injects the same instance into management and ChatViewModel; SampleHost owns an independent instance. Shutdown closes admission, cancels and drains admitted leases, and repeated shutdown awaits one shared completion.
- S8.4 coordination: replacement leases cover host publication and cleanup; publication is rejected after shutdown, unpublished replacements are disposed, and foreign/released leases fail validation. MainWindow routes embedded chat new/profile actions through host navigation and synchronizes active chat/sidebar/history. Profile refresh is presentation-only; settings reuse Core/provider validation and atomic replacement.
- S8.5 cancellation: per-generation CTS/identity is published before cancellable UI state; the shared operation lease spans stream enumeration, provider disposal, and persistence finalization. Late deltas are rejected. Display/evidence history retains cancelled prompts and partial output, while inference requests and restored conversations exclude cancelled/failed/incomplete exchanges and retain completed context. Controlled request-capture tests verify the boundary.
- S8.5 message presentation: `ChatMessageItem` exposes explicit role-derived speaker labels and nullable model/profile/timestamp metadata. `ChatControl` renders user messages right-aligned, assistant messages left-aligned, reasoning separately, and preserves wrapping, selection, copy, and incomplete status. Persisted turn metadata is used when available; missing historical metadata remains absent. Standalone and SampleHost inherit the same control.
- S8.6 message actions: `ChatControl` uses a fixed-size ellipsis button with a native WPF context menu. `Copy message` copies complete content; the read-only body retains selection/Ctrl+C. Fragment callbacks re-check generation identity/cancellation inside dispatch. Finalized persistent turn evidence is upserted by turn ID and rebuilt consistently on restore/reset/recovery. Standalone deletion preserves the active chat before commit, clears committed deleted identities, and rejected navigation restores the actual active ID.
- S8.6.1 management boundary: `DeleteAndReplaceAsync` invokes the host publication callback before releasing its shared lease and tracks successful persistence deletion explicitly. Precommit failures preserve the previous chat; postcommit replacement/refresh/publication failures raise `DeletionCommittedException`, clear invalid active state, and dispose affected chat. Rejected navigation restores the actual active ID with recursive selection suppressed.
- S8.6.1 message styling addendum: the reusable `ChatControl` uses a fixed 26x24 transparent three-dot button in a Grid overlay at the message bubble's upper-right header. Only header clearance is reserved; wrapped body content retains available width. Hover/focus feedback, native context menu, copy, accessibility, and selection are preserved.
- Local-only data. SQLite is not encrypted at rest by this slice; do not claim secure forensic deletion. DB artifacts are gitignored and no prompt/response content is added to diagnostics.

## S12 host-integrity semantics
- SampleHost supplies stable project GUIDs, stable markers, current observation text and revision, and accepted derived review data only when it matches the current revision. All injected host data is explicitly untrusted conversation-scoped context; it is not implicitly retrieved or persisted as a user turn.
- SampleHost uses a dedicated `%LOCALAPPDATA%\Local AI Toolkit\SampleHost\conversations.db` and `identity.json`; Standalone storage is not touched. The identity file maps stable project GUIDs to conversation GUIDs and stores the inspection profile GUID. Identity JSON is an index, not authoritative conversation content: missing identity starts a new index, while malformed, null, unknown, or duplicate mappings are rejected without resetting existing database rows. Older synthetic demo data is not migrated automatically and remains untouched.
- Host project selection restores the conversation, assigns fresh context, and publishes the active project/UI state under one borrowed `OperationCoordinator.OperationLease`. The embedded `ChatViewModel` refreshes current context under the same lease immediately before send, preventing stale observations from being used.
- Reviews capture project ID, exact source text/revision, and execution ID. Starting a review clears an older proposal; source edits invalidate it; only a completed, validated, current proposal can be accepted. Reject preserves original observations and acceptance stores only derived review data in the host session. Cancellation and shutdown retain admission through result publication and cleanup; failed/cancelled work cannot publish a stale proposal.
- SampleHost workflow state (source revisions, pending proposals, accepted derived reviews, and active project selection) is session-only. Persistent conversation/profile snapshots and conversation history survive restart. The host does not claim secure deletion or information erasure from prior generated responses.

## S6 profile semantics snapshot
- `AiProfile` is provider-independent configuration: stable ID, name/description, optional system instruction/model, nullable inference options, UTC timestamps, revision, and default designation. Explicit overrides win over profile values; persistent construction additionally requires explicit host-supplied provider-neutral defaults and stores a fully resolved snapshot.
- SQLite migration `20261209120000_AddAiProfiles` adds `AiProfiles`, a filtered unique default index, and nullable conversation profile provenance. Initialization creates one generic default assistant profile if none exists; the default cannot be deleted until another is selected. CRUD, duplication, default changes, import/export, and updates use the existing exclusive store owner and mutation gate; stale revisions conflict and imports never overwrite existing IDs.
- Profile-backed conversations persist the fully resolved system/model/options plus profile ID/revision as an immutable snapshot. Editing or deleting a profile does not alter an existing conversation. Imports validate atomically, reject overwrite/default changes unless opted in, and support import-as-copy. Existing non-profile creation remains unchanged.

## S16 controlled execution semantics
- `ToolHandlerRegistry` is host-owned and instance-scoped. Binding requires the current `ToolRegistry` registration and preserves exact registry/registration identity; handlers are never exposed through discovery. Removing or re-registering a tool invalidates the old binding.
- `ToolExecutionCoordinator` admits one nonqueued operation, rechecks current registration, handler binding, permission, trusted scope, classification, and exact validated invocation fingerprint, then invokes outside its lock. Read/analysis/proposal require `Allowed`; modification requires current `ApprovalRequired` plus a single-use approval; destructive/system execution is denied.
- Approval consumption is atomic before handler invocation. Replay keys are bounded and fail closed; consumed approvals are never restored. Cancellation, deadlines, handler failure, malformed result, and output-schema failure remain distinct from admission rejection and successful handler execution. Ownership remains until actual handler completion.
- Core does not dispose handlers; the host owns handler and coordinator lifetime. Execution is in-memory and nonpersistent. Declared output schemas reuse the existing restricted structured-schema validator.

## S16.1 admission and lifecycle semantics
- `ToolAuthorizationAuthority` owns the current immutable policy/scope snapshot. Execution ignores caller context as authorization proof and rejects obsolete policy/scope snapshots before admission.
- `ToolExecutionAuthority` is the replay boundary shared by coordinators. Invocation IDs are unique across registrations, execution IDs are unique independently, replay state is bounded, and capacity fails closed without eviction or reset.
- Admission validates authorization, registration, handler binding, approval, and replay in a defined sequence; handler code runs outside locks. Approval is consumed before handler invocation and is never restored. Handler ownership lasts through cancellation/deadline and actual completion/fault.
- Timeout observation is atomic; final status and typed error agree. Handler results remain available as evidence even when cancellation, timeout, or output validation changes the final execution outcome. Public diagnostics are bounded and sanitized.

## S16.2 trust-boundary semantics
- Every `ToolExecutionCoordinator` requires a non-null `ToolExecutionAuthority`; no caller-supplied policy/scope can authorize execution. The authority attaches one shared admission gate to the authorization, registry, handler, and approval state used by its coordinators.
- `TryAdmit` is the admission linearization point: it checks current authorization, registration, immutable handler binding, permission, replay capacity/identity, and approval consumption under the shared gate, then commits replay identities only after all checks succeed. Handler code runs after the gate is released.
- Failed pre-admission requests do not consume replay capacity. Successful admission never releases replay protection or restores approval, including cancellation, timeout, handler failure, or validation failure. Stale bindings can be removed, but rebinding requires a new registration identity.

## S16.3 handler identity semantics
- `ToolHandlerRegistry` retains a bounded tombstone for every registration identity that has ever acquired a binding. Removing the active handler clears only the callable binding; it never clears the identity reservation, so remove-then-bind and same-identity rebinding are rejected.
- `ToolExecutionAuthority` reserves binding identities across every attached handler registry. S16.3.1 wraps composition preflight and attachment in a process-local `CompositionSyncRoot`, then acquires the shared admission gate before component locks. Registry, handler, and authorization mutations use the same transition ordering. Failed composition leaves candidate ownership unchanged; this is an in-process guarantee, not distributed locking.
- A new registry registration identity can acquire a new binding. Stale binding cleanup remains safe after registry removal, but handler lifetime and disposal remain host-owned.

## S16.4 execution finalization semantics
- Public approval consumption enters the composition transition in `ToolApprovalCoordinator.TryConsume`: `CompositionSyncRoot -> shared admission gate -> approval state`. Execution admission uses the internal `TryConsumeForAdmission` path only while owning the correct shared gate, so it never acquires the composition barrier beneath that gate.
- An admitted execution owns the coordinator slot from admission through cancellation-source initialization, handler invocation/completion, output validation, result construction, and resource cleanup. The slot is released in one finalization boundary; a noncooperative handler therefore continues to block a competing execution until it actually returns.
- Final outcome precedence is deadline observed, then caller cancellation, then handler/result classification, then output-schema validation. An unrelated `OperationCanceledException` is a handler failure. Handler results remain attached as evidence when a later cancellation, deadline, or validation outcome changes the final status.
- Deadline measurement begins after admission during timeout-source initialization and is checked before invocation, after handler completion/fault, after output validation, and before publication. Cancellation/deadline can classify the outcome but cannot imply that handler side effects were reversed. Cleanup is best-effort only for owned in-memory resources; provider/handler ownership remains with the host.
- S16.4 focused execution/approval regressions pass 51/51 in the current Core test run. Remaining S16.5 debt is diagnostic sanitization, approval expiration hardening, and replay-focused test debt; no execution redesign is claimed here.

S16.3.2 focused execution/approval regressions pass 48/48 (27 execution-focused and 21 approval-focused), including concurrent conflicting composition, failed composition without partial state, concurrent handler mutation during attachment, exact shared-authority identity conflict, current-registration remove/rebind rejection, stale cleanup after registration removal, old-approval replacement rejection, and approval consumption concurrent with composition. S16.4 adds three execution regressions; the current combined focus passes 51/51 and the full deterministic Release suite passes 364/364 (Core 161, Ollama 84, Benchmarks 15, Storage 47, WPF 57). Public approval operations use `CompositionSyncRoot -> shared admission gate -> approval state`; internal consumption uses only `shared admission gate -> approval state` while execution admission holds the shared gate.

## Outstanding findings / tech debt
- S12.2 separates inference, schema validation, deserialization, and application publication. A completed inference without a current valid proposal is displayed as such; cancellation, source edits, stale execution identity, failed validation, and failed deserialization clear publication. Identity documents are validated and before-send rejects mismatched project/conversation mappings.
- S12.2.1 synchronizes observation snapshots and proposal publication, protects cancellation-source disposal, and catches approval/rejection admission failures in the desktop handlers. Exceptional navigation recovery remains a limitation: if replacement preparation fails after an unexpected partial host transition, the host reports the error and requires explicit reinitialization rather than claiming automatic rollback.
- S0-S11.2 are externally accepted; S12.2 remains implemented and pending external review (no self-approval).
- The S11 structured test-debt note remains: structured timeout, array item/length, and response numeric-precision boundary coverage must remain visible in future review reconciliation even though the existing structured suite covers the implemented validator paths.
- S12 desktop acceptance was user-confirmed for launch, both synthetic project conversations, isolation, structured extraction, missing-information preservation, reject, accept, source-revision integrity, and review cancellation. Cancellation recovery, restart restoration, shutdown during inference, and Standalone regression remain untested; speed was acceptable but slow and overall AI quality was not assessed.
- ChatControl follows the latest message after prompt submission, while streaming only when the user remains near the bottom. Upward user scrolling suspends following; returning to the bottom or submitting a new prompt resumes it. History reset/restoration schedules one coalesced scroll after layout.
- Phase A closes the remaining UI-gate corrections: normalized model fallback and explicit host validation, owner release for disposed idle faulted conversations, authoritative finalization preservation, and focused resolver/persistence regression coverage. Persistence faults remain explicit and require recovery; no persistence failure is suppressed.
- SQLite files are not encrypted at rest; local machine/account protection is the current boundary.
- Streaming reasoning separation remains deterministic-only with baseline `qwen2.5:7b` (KI-004).
- Server-side Ollama cancellation is not claimed/verified beyond client/transport cancellation.
- Cold unload verification remains best-effort (KI-003).
- Pre-existing analyzer warnings (CA1707 etc.) remain; generated migration warnings are suppressed locally.
- `.NET 10` SDK remains local-only (KI-001).

## Environment and verification
- Windows 11; repo `https://github.com/FossProf/Local-AI-Toolkit.git`, branch `main`.
- Local SDK: `.\.dotnet\dotnet.exe` (gitignored; `10.0.100`, `global.json` roll-forward latestFeature).
- Commands (repo root):
```powershell
& ".\.dotnet\dotnet.exe" --info
& ".\.dotnet\dotnet.exe" restore LocalAI.Toolkit.sln
& ".\.dotnet\dotnet.exe" build -c Debug --no-restore
& ".\.dotnet\dotnet.exe" build -c Release --no-restore
& ".\.dotnet\dotnet.exe" test -c Release --no-build --filter "Category!=Live"
```
- S5 baseline verified: Debug/Release builds pass (0 errors; pre-existing Release warnings remain); deterministic tests 146 passed / 0 failed (Core 35, Ollama 82 `Category!=Live`, Benchmarks 15, Storage 14).
- S5.1 continuation: restore passed; Debug and Release solution builds passed (0 errors; existing analyzer warnings remain in Debug); deterministic tests passed 157/157 (Core 35, Ollama 82, Benchmarks 15, Storage 25). Existing S4.1 inspection evidence was not reconstructed.
- S5.2 verification: restore passed; Debug and Release solution builds passed (0 errors; analyzer/style warnings remain); full deterministic Release tests passed 160/160 (Core 35, Ollama 82, Benchmarks 15, Storage 28). Targeted persistence race regressions passed. Existing S5/S5.1 live evidence was retained; no new live inference was required.
- S6 focused verification: profile/storage tests passed 33/33 in Debug.
- S6 final verification: restore; Debug/Release builds passed with 0 errors; deterministic Release tests passed 165/165 (Core 35, Ollama 82, Benchmarks 15, Storage 33). Live qwen2.5:7b profile check passed: identical prompt produced PROFILE_ALPHA and PROFILE_BETA under distinct synthetic instructions; settings, usage, and restored snapshot metadata are recorded in `docs/TESTING.md`. No model installation or benchmark rerun.
- S6.2 verification: approved elevated restore and Debug/Release builds passed with 0 errors/0 warnings; deterministic Release tests passed 170/170 (Core 35, Ollama 82, Benchmarks 15, Storage 38). KI-006 was resolved without changing permissions or SDK targets.
- S7 Phase A verification: exact normalized model fallback and null host-option rejection are covered by 3 Core tests; existing persistence race/recovery tests remain part of the suite. A focused owner-release hook now removes only a disposed idle faulted conversation's in-process owner marker.
- S7.1 WPF verification: both Release hosts exposed interactive windows after correcting the incomplete copied timeout defaults. Standalone streamed `S7_1_OK` with qwen2.5:7b, showed Reachable/Available, visibly marked a cancelled partial response incomplete, and completed `S7_1_AFTER_CANCEL` afterward. Exact timings and token counts are in `docs/TESTING.md`.
- S7.2 verification: lifecycle admission now serializes initialization, sends, profile changes, reset, recovery, and shutdown; repeated disposal shares one completion; restored profile provenance and selected-model readiness are surfaced; failed/cancelled output is incomplete; provider defaults use a fresh 600-second inference deadline and max output 2048. Release restore/build/tests passed; both hosts launched and closed, Standalone restored persisted history, and a synthetic qwen2.5:7b inspection request completed in 00:02:54.7456812 with 413 total tokens.
- S8 verification: Standalone now exposes conversation list/search/open/new/rename/delete, profile management, import/export controls, validated local settings, and the reusable ChatControl. Release manual launch showed persisted conversations, the restored active chat, profile controls, and settings defaults; clean close was observed. Full multi-step live management and two-profile inference flows remain unexecuted.
- S8.1 corrections: new conversation creation resolves the selected/default profile with complete host defaults; navigation selection is published after replacement creation succeeds; explicit mutation IDs, serialized management admission, nullable inherited profile options, profile-catalog refresh, atomic validated settings, explicit readiness refresh, and idempotent Standalone/SampleHost shutdown are implemented. Focused isolated settings tests pass 4/4; Debug/Release builds pass with 0 errors; full deterministic Release tests pass 187/187. A fresh desktop launch attempt produced no top-level window (`MainWindowHandle=0`) for either normal or isolated Standalone process and no startup log, so required live workflow evidence remains unavailable and is not inferred.
- S8.2 verification: focused lifecycle regressions pass 4/4. Approved elevated restore passed; Debug/Release solution builds passed with 0 errors; full deterministic Release tests pass 191/191 (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 11). New tests use controlled barriers/failures and isolated temporary databases; no desktop or live inference was run.
- S8.3 verification: focused WPF/Standalone behavioral tests pass 15/15; approved elevated restore passed; Debug/Release solution builds passed with 0 errors; full deterministic Release tests pass 195/195 (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 15). User independently verified S8.1 basic launch, saved conversation display, and normal close; the full management workflow remains unverified. No new desktop/live inference was run.
- S8.3.1 verification: approved elevated restore passed; Debug/Release solution builds passed with 0 errors; full deterministic Release tests pass 202/202 (Core 39, Ollama 83, Benchmarks 15, Storage 43, WPF 22). The seven required shared-coordinator regressions pass 7/7 with controlled synchronization and actual host-composition coordinator injection. No desktop/live inference was required.
- S7.1 lifecycle verification: the initial close race was reproduced and corrected; shutdown now awaits active cleanup before deferred final close. Two-profile switching and forced unavailable-runtime GUI checks were not performed (profile management is S8 scope; the user's Ollama service was not stopped).
- S5.1 live isolation/deletion check (actual): `qwen2.5:7b` produced `ALPHA-ISOLATED` and `BETA-ISOLATED` for distinct prompts, with usage 34/6/40 and 35/6/41; metadata round-tripped, histories stayed isolated, deletion left the first conversation and made the second not found. No new model or benchmark rerun.
- S5.2 targeted deterministic regressions now include live-turn restore/recovery ownership rejection, authoritative reset/finalization, dual abandonment failure/recovery, and disposal-after-admission. Existing S5/S5.1 live evidence is retained; no new live inference was required. S4.1 inspection evidence is explicitly unavailable beyond the existing recorded entry.
- S5 live `qwen2.5:7b` (actual, 2026-12-09, temp DB/harness not committed): ready health `0.40.21`; two persisted turns completed (`stored`, `ORCHID`); rename persisted; a new store/provider restored the conversation with system + two completed exchanges; a third turn recalled `ORCHID`; an unfinalized turn was recovered as `Interrupted` (not committed); list reported one conversation with four turns. No model installs, no Ollama stop, no benchmark rerun.

## Deferred functionality
- S8.6 UI enhancements deferred: top-level application menu, collapsible sidebars, draggable GridSplitters, broader fixed-size controls, expanding central chat workspace, configurable themes/typography, persistent workspace preferences, host-controlled appearance, and configurable assistant identity.
- S8 standalone management UX, higher-level headless API (S10), structured output (S11), sample management integration (S12), tools/agents/permissions/audit (S13-S17), attachments/dictation (S18), hardening/packaging (S19-S21), FieldNote integration (S22).

## Next action / acceptance gate
- S8.4 verification: focused WPF regressions pass 30/30. Release Standalone restored saved conversations/profile provenance, completed the fresh synthetic qwen2.5:7b request in 00:00:57.7739143 with 125 tokens, and closed cleanly. SampleHost launched after Standalone released the exclusive database. Full ten-step management workflow remains unverified.
- S8.5 verification: focused cancellation/context regressions and the full deterministic suite pass after restore and Debug/Release builds. Release Standalone showed a long `S85_MARKER_A` stream, cancellation with visible partial evidence marked `Incomplete — cancelled`, then a separate exact `S85_RECOVERY_OK` response. A patched relaunch was attempted, but the desktop session exited before restored partial evidence and repeated recovery could be captured; that restore-specific live check remains unverified. Settings persistence was not retested; no live request-content logging was enabled.
- S8.5 addendum verification: WPF presentation regression passed; full deterministic Release suite passed 215/215 after Debug/Release builds. Desktop visual acceptance for the addendum was not separately run.
- If a fresh session must continue pre-acceptance work, read this file plus `docs/PROJECT_STATE.md`, `docs/ARCHITECTURE.md` (S8.4 section), and `docs/TESTING.md` (S8.4 section).
- S8.6 verification: restore passed; Debug/Release builds passed with 0 errors; deterministic Release tests passed 218/218 (Core 41, Ollama 83, Benchmarks 15, Storage 45, WPF 34). Release Standalone showed compact message actions, native copy menu, role/alignment/wrapping metadata, and restored incomplete status; actual clipboard paste of `what is your primary focus?` succeeded. Desktop settings save/restart and SampleHost launch were not rerun.
- S8.6.1 verification: Debug/Release builds passed with 0 errors in the approved elevated environment; deterministic Release tests passed 220/220 (Core 41, Ollama 83, Benchmarks 15, Storage 45, WPF 36). Un-elevated SDK metadata access remains an environment limitation recorded as KI-017.
- Styling addendum verification: focused WPF Debug/Release builds passed with 0 errors and focused WPF tests passed 36/36. No broader UI redesign was introduced.

# S9 - Host context injection

S0-S12.3 are externally accepted. S13 is implemented and pending external review; do not start S14. Final S8 user acceptance was 9/9 passed with no additional observations; the deterministic S8 baseline was 220 tests. Deferred UI enhancements and residual application-management hardening remain documented and unchanged.

Core now exposes `LocalAI.Core.Context.HostContextItem`, `HostContextScope`, `ContextBudget`, and immutable `HostContextSnapshot`. `ChatConversation` supports explicit conversation context replacement/removal/clear and optional request-scoped context on `SendAsync`/`StreamAsync`; `ChatViewModel` exposes coordinated async replacement/removal. SampleHost demonstrates synthetic `HOST_ALPHA` and `HOST_BETA` replacement.

Semantics: context is host-supplied only, isolated per conversation, deterministically ordered, character-budgeted, and captured before inference. It is rendered as untrusted user-role reference data after resolved system/profile instructions and completed history, before current input. It is never a system instruction, user-history entry, turn-evidence field, or persistent/restored inference context. Request-scoped context expires after that request; conversation context remains only until explicit replacement/removal or conversation disposal. No filesystem/database retrieval, global mutable context, exact token budget, or prompt-injection guarantee is provided.

Verification: approved elevated restore, Debug/Release builds, and deterministic Release tests passed 227/227 (Core 47, Ollama 83, Benchmarks 15, Storage 46, WPF 36). The un-elevated Windows SDK metadata access failure remains KI-017. Release SampleHost launched and displayed the HOST_ALPHA/HOST_BETA controls and existing chat surface; no live context inference was run, so outgoing live prompts and model instruction-following remain unverified. No S10 work started.

## S9.1 host context integrity

S9.1 is externally accepted. `HostContextSnapshot` now validates null/invalid-scope/duplicate/malformed entries and measures the exact structured JSON rendering, including trust framing, source labels, separators, escaping, and combined conversation/request items. Overflow is rejected before persistent begin or provider execution. Reserved delimiters inside payload text are escaped; prompt-injection immunity is not claimed.

`ChatViewModel.SendAsync(IReadOnlyList<HostContextItem>?, CancellationToken)` adds explicit request-scoped forwarding under the existing shared coordinator; `SendAsync()` remains the ordinary UI path. Injected payload remains transient and is excluded from persistence/replay, but assistant responses containing derived facts are ordinary completed history and may be persisted/replayed. Removing context is not information erasure; separate conversations are required for project isolation.

S9.1 focused tests pass 10/10 (Core 8, WPF 1, Storage 1); full deterministic Release verification passes 232/232 (Core 50, Ollama 83, Benchmarks 15, Storage 47, WPF 37). Release SampleHost completed HOST_ALPHA with displayed prompt `What is the current project marker?`, output `The current project marker is "HOST_ALPHA".`, outcome Completed, 315 displayed tokens, and `00:01:16.3345565`. HOST_BETA completed with the manually duplicated submitted prompt `What is the current project marker?What is the current project marker?`, output `The current project marker is \`HOST_BETA\`.`, 350 displayed tokens, and `00:00:25.8896157`. The GUI does not expose raw request arrays; deterministic capture tests cover exact composition.

## S10 headless programmatic AI requests

This section supersedes the historical S9 note above that says no S10 work had started.

S10 is externally accepted. `LocalAI.Core.Headless.HeadlessAiService` accepts immutable stateless requests, resolves optional profiles with existing precedence, composes explicit context and input without history, and calls a borrowed `IChatProvider` or `IStreamingChatProvider`. It never constructs/disposes providers, persists, retries, or reuses mutable context. Results preserve content, separate reasoning, completion outcome, usage, timing, and typed provider failure information; `ChatViewModel.ClearContextAsync` is a convenience for explicit UI context removal.

## S10.1 headless execution lifecycle integrity

S10.1 is externally accepted. The public streaming wrapper captures the immutable request before enumeration. The private iterator disposes only the provider enumerator in a `finally`, including early abandonment, cancellation, provider failure, malformed EOF, natural completion, and consumer disposal after terminal delivery. Cleanup completes before terminal publication; cleanup failure downgrades a would-be success while retaining partial content/reasoning. Cancellation is checked before accepting deltas or terminal success, and the borrowed provider is never disposed.

Focused lifecycle tests pass 12/12; S10.1 is externally accepted. Its qwen2.5:7b evidence remains in `docs/TESTING.md`.

S0-S12.3 are externally accepted. S13 is implemented and pending external review; do not start S14.

## S12 independent application integration

`LocalAI.SampleHost` now demonstrates independent host composition using public APIs: one host-owned Ollama provider, SQLite store, shared `OperationCoordinator`, embedded `ChatViewModel`, and `HeadlessAiService`. It has no dependency on `LocalAI.Standalone` and creates no provider per operation.

The sample workflow has two synthetic projects with editable observations, separate persisted project conversations, project-scoped context markers, a dedicated structured inspection profile, validated JSON preview, and explicit accept/reject controls. Rejected results leave source observations unchanged; accepted results retain only derived application state. The schema permits unavailable facts to remain null and schema validity is not an engineering-accuracy claim.

Deterministic S12 coverage is included in the WPF test assembly: five public-path integration tests. S12.3 user acceptance was 5/5 PASS with no additional observations. See `docs/INTEGRATION.md` for the manual acceptance procedure and integration boundaries.

## S13 agent tool abstractions

S12.3 is externally accepted. S13 is implemented and pending external review; do not start S14.

`LocalAI.Core.Tools` contains immutable provider-neutral `ToolDefinition`, `ToolInvocationRequest`, `ValidatedToolInvocation`, `ToolInvocationResult`, `ToolInvocationError`, status/error enums, registration identities, risk classifications, and the future `IToolHandler` contract. `ToolRegistry` is created and owned by each host, validates bounded metadata and the existing restricted JSON Schema subset, rejects duplicate deterministic IDs, returns sorted read-only metadata snapshots, validates bounded invocation arguments, and has no global state. Validated invocations have no public constructor, bind to registry/registration identity, and must pass `IsCurrent` before any future admission.

Tool classifications are metadata only. Registration does not authorize execution. S14.1 adds exact validated-invocation fingerprints, immutable policy IDs, strict registration/scope identity validation, and fail-closed classification handling. S14 uses host-issued exact registration/scope grants and explicit denials with deny-by-default evaluation: read/analysis/proposal may be allowed, modification is approval-required, and destructive/system execution is denied. S15 adds a host-owned approval coordinator bound to exact invocation fingerprint, registration, policy, and trusted scope. S15.1 preserves historical approval resolutions while preventing expired approvals from admission, rechecks the exact deadline before approval publication, bounds terminal retention with deterministic cleanup, and rejects duplicate active requests atomically. S15.2 removes only the exact inactive records needed at a full capacity, protects pending/unexpired approved requests, and treats both as active duplicates. Only fresh ApprovalRequired decisions enter Pending; admission checking does not execute tools. No dispatcher, model-directed calling, approval UI, persistence, filesystem/process operation, or live inference was added. Focused approval/permission/registry tests pass 57/57; the full deterministic Release suite passes 334/334. Preserve S12 residual desktop verification debt and existing technical limitations. Output-schema enforcement and execution remain deferred to S16.
