# Changelog - LocalAI Toolkit

S16 was accepted for progression at `a57af85` after the conditional S16.5 acceptance at `7f27945`. Earlier entries record review status at the time of each change.

### Added (S18.1 - Local attachment infrastructure, pending external review)

- Added bounded, local TXT, Markdown, CSV, JSON, XML, and DOCX extraction with immutable in-memory attachment snapshots and typed diagnostics.
- Added reusable WPF attachment selection, extraction status, removal, and one-request inclusion. Named reference excerpts use the existing untrusted context rendering and budget.
- Added format, resource-limit, malformed-file, cancellation, archive-expansion, privacy, and chat-integration regressions. No package dependencies were added.

### Fixed (S17.1 - Audit enforcement and integrity, accepted for progression at `1ec208d`)

- Bound the audit store and cooperative write deadline to an explicit authority policy shared by all coordinators and execution entry points. Audited modifications fail closed when the admission write is unconfirmed by its deadline.
- Validated audit evidence across event kind, admission, handler completion, validation, typed errors, final status, and side-effect uncertainty. SQLite continues to reject conflicting terminal events and out-of-order admission.
- Retained exact admission and terminal records and separate write statuses. Awaiting each write to settle preserves ownership and enables exact-record reconciliation without retrying handler execution.

### Added (S17 - Persistent tool execution audit, conditionally accepted at `34c285d`)

- Added provider-independent audit records, outcomes, and paginated queries. Opt-in audited execution requires durable admission evidence before modification and reports audit write failures separately from execution.
- Added the append-only SQLite audit table with idempotent writes, unique terminal events per attempt, and uncertain interruption evidence on restart. The additive migration preserves conversations, turns, and profiles.
- Limited persisted evidence to explicit allowlisted fields and added regression coverage for privacy, storage failures, restart, migration, and concurrent appends.

### Fixed (S16.5.1 - Final acceptance closure, accepted for progression)
- Added immutable audit-safe `ToolExecutionEvidence` with restricted identities, statuses, validation flags, typed errors, elapsed duration, and side-effect uncertainty. Operational output continues through `ToolExecutionResult`.
- Deadline timer disposal and cancellation callback draining precede cancellation resource disposal. Callback faults become typed cleanup evidence, and ownership spans terminal result construction.
- Record expiration for all relevant approval records whenever a lifecycle clock sample observes their deadline. Use the same observation when allocating retained capacity. Added direct regressions for backward-clock revival, expiration at publication, exact retention and replay limits, and concurrent single-use consumption.
- Replaced the real-time deadline regression and the handler-time cancellation regression with controlled deadline signaling and cancellation during schema validation. Added initialization recovery, noncooperative handler ownership, callback cleanup, result construction ownership, and projection boundary coverage.

### Fixed (S16.5 - Execution evidence and final acceptance, conditionally accepted)
- Removed the independent real-time deadline CTS timer; the injected `TimeProvider` timer now provides the only cooperative cancellation signal, while monotonic elapsed time classifies deadlines.
- Kept execution ownership through handler completion, validation, cleanup, final classification, and terminal result construction. Added sanitized immutable evidence, side-effect uncertainty, bounded diagnostics, and safe retention of only correlated successful schema-valid output.
- Added focused evidence-boundary and diagnostic-limit regressions; the combined execution/approval focus passes 53/53.

### Fixed (S16.4.1 - Final outcome consistency; pending external review)
- Unified admitted execution finalization behind one classifier with deterministic deadline, cancellation, failure, invalid-result, schema, and success precedence.
- Added injectable monotonic deadline timing, explicit handler completion evidence, independent cleanup attempts, and bounded cleanup diagnostics that do not replace primary execution evidence.
- Added elapsed-deadline and completion-evidence regressions; the focused execution/approval suite now passes 52/52.

### Fixed (S16.4 - Execution finalization and cancellation integrity; pending external review)
- Separated public approval consumption from the internal admission-only path; public consumption participates in composition synchronization while internal consumption requires ownership of the attached shared admission gate.
- Kept admitted execution ownership through cancellation-source setup, handler completion or fault, output validation, result construction, and cleanup, with deterministic deadline/cancellation precedence and recovery for subsequent execution.
- Preserved handler evidence for terminal cancellation, timeout, and validation outcomes; unrelated cancellation exceptions remain handler failures. Added focused lifecycle regressions; the combined execution/approval focus passes 51/51.

### Fixed (S16.3 - Handler identity integrity; pending external review)
- Made handler registration identity reservations permanent for the bounded lifetime of a handler registry; removal no longer permits rebinding.
- Extended binding identity ownership across handler registries sharing one execution authority and preflighted composition to avoid partial attachment.

### Fixed (S16.3.1 - Composition atomicity and regression precision; pending external review)
- Serialized authority composition and local-to-shared ownership transitions with a process-local composition barrier, preserving preflight-before-attachment semantics and the existing shared admission gate.
- Added controlled regressions for conflicting composition, concurrent binding mutation, corrected remove-only rebinding behavior, stale cleanup, and rejection of old approvals against replacement registrations.

### Fixed (S16.3.2 - Complete composition synchronization; pending external review)
- Synchronized public approval creation, resolution, revocation, expiration, cleanup, and admission queries across the composition-to-shared-gate transition without acquiring the composition barrier from execution admission.
- Corrected shared-authority and stale-cleanup regressions, and added controlled approval-consumption/composition coverage.

### Fixed (S16.2 - Execution trust boundary enforcement; pending external review)
- Removed authority-free and caller-authorized execution compatibility paths.
- Consolidated authorization, registration, handler binding, approval, replay, and mutation coordination behind one shared admission gate and explicit `TryAdmit` linearization point.
- Committed replay identities only after successful admission, preserved stale-binding cleanup without rebinding, and retained host-owned handler execution outside admission locks.

### Fixed (S16.1 - Execution admission and lifecycle integrity; pending external review)
- Added host-owned current authorization snapshots and shared execution authority replay protection across coordinators.
- Rejected stale policy/scope callers, reused invocation or execution identities, stale handler bindings, and replay-capacity overflow without eviction or reset.
- Tightened admission ordering, atomic timeout observation, status/error consistency, approval timestamp capture, handler lifecycle ownership, and bounded sanitized diagnostics.

### Added (S16 - Controlled tool execution; pending external review)
- Added host-owned handler bindings and a provider-neutral execution coordinator with exact registry/registration identity checks, nonqueued single-operation admission, cancellation/deadline handling, and bounded replay protection.
- Added atomic single-use consumption of current approved modification requests; destructive and system-execution classifications remain fail-closed.
- Added typed execution results for rejection, success, handler failure, cancellation, timeout, malformed handler results, and output-schema violations. Output validation reuses the existing restricted structured-schema validator.

### Added (S13 - Agent tool abstractions; pending external review)
- Added provider-neutral immutable tool definition, invocation, validated-argument, result, typed status/error, risk-classification, and future handler contracts under `LocalAI.Core.Tools`.
- Added instance-scoped thread-safe `ToolRegistry` with deterministic identifiers, duplicate rejection, existing restricted-schema validation, immutable discovery snapshots, lookup, enumeration, removal, and invocation argument validation.
- Kept registration metadata-only: no dispatcher, model-directed invocation, handler discovery, permission, approval, filesystem, process, or persistence behavior was added.

### Fixed (S13.1 - Tool contract integrity; pending external review)
- Prevented public construction of validated invocations and bound them to originating registry and registration identities, with current-registration checks invalidated by removal/re-registration.
- Added bounded tool metadata, argument, and result JSON limits, absolute identifier validation, read-only registry snapshots, defensive diagnostics copies, and strict result status/error/correlation invariants.

### Added (S14 - Tool permission enforcement; pending external review)
- Added immutable host-issued permission policy, grant/denial, trusted scope, evaluation-context, typed decision, and decision-reason contracts.
- Added deterministic fail-closed evaluator with current registration/cross-registry checks, deny-by-default scope grants, explicit denial precedence, approval-required modification handling, and unconditional destructive/system denial.
- Kept permission evaluation separate from validation, approval workflow, and execution; no provider, model, UI, filesystem, or process integration was added.

### Fixed (S14.1 - Permission integrity and regression recovery; pending external review)
- Bound decisions to the exact validated invocation argument fingerprint and immutable policy snapshot identity; decisions cannot be reused across argument changes or policy replacement.
- Added strict registration identity and bounded trusted scope validation, explicit supported-classification handling, and fail-closed unknown classification behavior.
- Diagnosed the prior WPF test-host hang with bounded blame-hang verification; all 57 WPF tests completed without a reproducible lifecycle defect.

### Added (S15 - Human approval workflow; pending external review)
- Added immutable host approval request, resolution, status, trusted-scope, admission-result, and bounded lifecycle contracts.
- Added instance-scoped thread-safe `ToolApprovalCoordinator` with fresh ApprovalRequired admission, exact invocation/registration/policy/scope binding, terminal single-winner resolution, injectable-clock expiry, invalidation, cancellation, rejection, and non-executing future admission checks.
- Preserved separation from tool execution, approval UI, persistence, model authority, and handler dispatch.

### Fixed (S15.1 - Approval lifecycle integrity; pending external review)
- Expired approved requests now retain historical resolution while failing future admission with a typed expiration reason.
- Added exact-deadline approval checks, deterministic terminal cleanup with bounded retention, and atomic duplicate pending-request rejection.

### Fixed (S15.2 - Approval retention and eligibility integrity; pending external review)
- Corrected capacity handling to evict only the exact number of inactive records required, preserving pending and unexpired approved requests.
- Added active duplicate protection for unexpired approvals and final deadline checks before eligible admission is returned.

### Fixed (S12.2 - Host publication and isolation integrity; pending external review)
- Distinguished inference, schema validation, deserialization, and application proposal publication outcomes; cleared stale proposals on admitted review and rejected cancelled, failed, and stale results.
- Added controlled regressions for source edits during review, failed review, cancellation/shutdown, conflicting acceptance, duplicate identity mappings, and mismatched project/conversation sends.
- Validated persistent host identity mappings and documented the dedicated SampleHost database path without altering Standalone storage.

### Fixed (S12.2.1 - Final host stabilization; pending external review)
- Protected review cancellation against concurrent CTS disposal without invoking cancellation callbacks under workflow state locks.
- Synchronized observation snapshots, publication, acceptance, and rejection; late noncooperative completions cannot publish stale proposals.
- Added desktop admission-failure handling and focused cancellation, publication-race, and conflicting-rejection regressions.

### Added (S12.3 - Acceptance reconciliation and chat scrolling; pending external review)
- Recorded the user-confirmed S12 desktop acceptance and retained untested recovery, restart, shutdown, and Standalone scenarios as verification debt.
- Added coalesced reusable ChatControl auto-follow behavior for prompt submission, near-bottom streaming, bottom resume, and history restoration without provider or persistence changes.

### Added (S12 - Independent application integration; pending external review)
- Extended `LocalAI.SampleHost` with two synthetic project identities, editable observations, separate persisted project conversations, project-scoped context, embedded chat, a dedicated structured inspection profile, on-demand validated review, and explicit accept/reject controls.
- Reused one host-owned Ollama provider, SQLite store, operation coordinator, and headless service; no provider is created per operation and no Standalone/SPINgen/FieldNote dependency was introduced.
- Added public-path integration regressions for project conversation initialization/isolation, context marker isolation, and source preservation after review rejection.

## [Unreleased]

### Fixed (S11.2 - Exact structured numeric semantics; pending external review)
- Replaced conversion-only numeric validation with bounded exact decimal normalization across schema keywords, enum/const comparison, integer checks, bounds, and the complete response tree.
- Rejected excessive precision, underflow, overflow, and unbounded exponent growth without floating-point rounding or silent approximation.
- Added nested numeric, exponent-equivalence, boundary, duplicate-property, typed-deserialization, and malformed-schema regressions.
- Documented `LastStreamCleanupFailure` as service-level diagnostic evidence rather than request-correlated result data.

### Fixed (S11.1 - Structured validation integrity; pending external review)
- Enforced the documented restricted schema subset recursively, including size and numeric bounds, unique metadata arrays, duplicate schema/response properties, semantic enum/const comparison, Unicode lengths, decimal-range numeric semantics, validation depth, and diagnostic limits.
- Preserved Completed inference status independently from post-receipt validation resource limits and exposed abandoned stream cleanup failures without disposing borrowed providers.
- Added focused malformed-schema, semantic-equality, resource-outcome, and abandonment-cleanup regressions; corrected the live missing-information fixture to permit and request null for every omitted field.

### Added (S11 - Structured AI output; pending external review)
- Added provider-independent structured headless contracts and execution with bounded JSON Schema validation, raw/validated results, typed deserialization, diagnostics, metrics, cancellation, and separate inference/validation outcomes.
- Added explicit unsupported-provider behavior and native Ollama `format` schema serialization without changing ordinary text requests. No references, network retrieval, repair, extraction, retries, or persistence are introduced.
- Added deterministic Core and Ollama capability tests.
- Retained primary and cleanup failure evidence on headless stream terminal results without changing borrowed-provider ownership.

### Fixed (S10.1 - Headless execution lifecycle integrity; pending external review)
- Captured streaming request snapshots at public API invocation and guaranteed borrowed provider-enumerator disposal through natural completion, early abandonment, cancellation, provider failure, malformed EOF, and post-terminal consumer disposal.
- Delayed terminal publication until cleanup completed; cleanup failures now replace would-be success with typed failure while preserving accumulated content/reasoning. Late fragments after cancellation are rejected and subsequent execution remains available.
- Added controlled stream lifecycle regressions and corrected live assertions to require Completed infrastructure outcomes while reporting extraction/content quality independently.

### Added (S10 - Headless programmatic AI requests; pending external review)
- Added `LocalAI.Core.Headless.HeadlessAiService`, immutable request/result/update contracts, profile/default/override resolution, stateless structured context composition, non-streaming and streaming execution, cancellation, typed failure outcomes, reasoning separation, usage, and timing.
- Preserved borrowed provider ownership: the service never constructs or disposes providers, persists requests, reuses history, or retries. Added `ChatViewModel.ClearContextAsync` and zero-cost empty-context handling.
- Added deterministic headless Core and WPF coverage plus an opt-in qwen2.5:7b live harness. No structured-output framework or S11 work.

### Fixed (S8.5 - Cancellation integrity; pending external review)
- Initialized per-generation cancellation ownership before publishing cancellable UI state, retained the shared lease through stream cleanup/finalization, and suppressed late fragments by generation identity.
- Separated display/persisted evidence from inference context. Cancelled/failed/incomplete exchanges remain visible and auditable but are excluded from later requests, including restored persistent conversations; completed exchanges remain usable context.
- Added controlled cancellation, late-fragment, request-boundary, restored-context, and WPF cleanup regressions. Release desktop verification observed cancellation followed by a distinct exact `S85_RECOVERY_OK` completion with qwen2.5:7b.
- No S9 work was performed. Settings persistence remains untested in this slice.

### Added (S8.5 addendum - Chat message identification; pending external review)
- Added explicit role-based speaker labels and reusable message-card presentation: user prompts right-aligned, assistant responses left-aligned, reasoning separate, distinct backgrounds, wrapping, selection, and copy support.
- Displayed actual response model, available profile identity, and persisted timestamps without fabricating missing historical metadata. Restored incomplete/cancelled status remains visible.
- Added `MessagePresentationUsesExplicitRoleAndResponseMetadata`; full deterministic verification passed 215/215. No schema changes or S9 work.

### Fixed (S8.4 - Final standalone readiness; pending external review)
- Extended shared operation ownership through replacement publication and cleanup, validated borrowed leases, and added dispatcher-safe busy-state subscriptions with disposal unsubscription.
- Routed embedded chat creation/profile selection through the standalone host, synchronized active identity/sidebar/history, hardened failed deletion/replacement recovery, and retained immutable profile snapshots.
- Reused provider/Core settings validation, added non-finite/range/atomic-replacement regressions, and completed Release desktop verification with qwen2.5:7b. The full ten-step management workflow remains a user-acceptance item.
- Focused WPF regressions passed 30/30; no S9 work was performed.

### Fixed (S8.3.1 - Shared operation coordinator; pending external review)
- Replaced independent Standalone/chat operation gates and the one-way busy probe with one lease-based `OperationCoordinator` per composed host/chat environment.
- Shared admission now covers generation, navigation, replacement cleanup/publication, cancellation, failures, and shutdown drainage; conflicting operations fail immediately and no replacement publishes after shutdown admission closes.
- Added seven controlled behavioral regressions using the same coordinator instances as host composition. Restore and Debug/Release builds passed with 0 errors; deterministic Release tests passed 202/202. No S9 work or live inference was performed.

### Fixed (S8.3 - Standalone operation coordination; pending external review)
- Standalone and reusable chat operation admission now rejects conflicting work instead of queueing stale intent, exposes effective busy state, and rejects overlapping sends explicitly.
- Replacement conversations publish selection only after chat preparation succeeds; refresh-driven selection events are suppressed; failed deletion persists before disposing the active chat and retains it on failure.
- Added deterministic WPF/Standalone behavioral coverage for generation/navigation conflicts, failed replacement, busy mutation rejection, and profile refresh immutability.
- Verification: restore, Debug/Release builds, and 195 deterministic Release tests passed. No new desktop or live inference verification was performed.
- User independently verified the S8.1 basic launch path as PASS (open, saved conversations displayed, normal close); full management workflow remains unverified.

### Fixed (S8.2 - Core lifecycle closure; pending external review)
- Finalization now publishes committed assistant history and revision together with active-turn release and `Idle` state after the authoritative persistence commit.
- Disposal during a finalization failure releases only the disposed conversation's owner marker after cleanup, preserving recoverable evidence and protecting live owners.
- Failed and cancelled reset paths preserve the committed memory/database boundary; controlled regressions cover finalization publication, owner release/recovery, and reset consistency.
- Verification: restore, Debug/Release builds, and 191 deterministic Release tests passed; no desktop/live verification was required or run.

### Fixed (S8.1 - Standalone functional integrity; pending external review)
- New standalone conversations are created through the selected/default profile resolver with complete host defaults, preserving immutable configuration snapshots.
- Serialized standalone admission now commits navigation selection only after replacement creation succeeds, captures explicit conversation mutation IDs, refreshes chat profile catalogs, and shares idempotent shutdown completion across Standalone and SampleHost.
- Profile editor fields preserve nullable inherited options; settings validation rejects malformed/non-loopback values and saves through same-directory atomic replacement. ChatControl exposes explicit provider/model readiness refresh.
- Focused isolated settings regressions were added. No S9 work was started.

### Added (S6 - Configurable AI profiles; pending external review)
- Added provider-independent profile contracts with stable identity, descriptive/system configuration, optional model, inference settings, UTC metadata, revisions, default designation, field-by-field resolution, and version-1 JSON import/export validation.
- Added SQLite `AiProfiles` persistence with non-destructive migration, revision-checked CRUD/duplication, transactional default changes, one-default uniqueness, generic built-in assistant profile, cancellation-aware operations, and overwrite-rejecting imports.
- Added profile-backed in-memory and persistent conversation construction. Persistent conversations store profile provenance plus the resolved model/system/options snapshot; later profile edits or deletion do not change restored conversations. Existing non-profile paths remain supported.

### Verification (S6)
- Profile/storage deterministic suite: PASS, 33/33 in Debug; full Release deterministic suite: PASS, 165/165 (Core 35, Ollama 82, Benchmarks 15, Storage 33). Restore and Debug/Release builds passed with 0 errors.
- Targeted live profile check passed with `qwen2.5:7b`: identical prompt `What is your profile marker?` produced `PROFILE_ALPHA` under `Always answer exactly PROFILE_ALPHA.` and `PROFILE_BETA` under `Always answer exactly PROFILE_BETA.`; settings were temperature 0.1, context 4096, max output 16, keep-alive 15m; usage was 25/3/28 and 26/4/30 prompt/completion/total. Persistent restoration retained Alpha's original instruction after profile editing. No model installation or benchmark rerun.

### Hardened (S6.1 - pending external review)
- Hardened profile validation, provider-neutral snapshot resolution, atomic import validation, import-as-copy, normalized persisted records, and default metadata timestamps.
- Core/Storage builds passed and Storage deterministic tests passed 33/33. Full solution build was environment-blocked by denied Windows SDK metadata access; retained S6 live evidence and did not run new inference.

### Completed (S6.2 - pending external review)
- Corrected normalized model precedence and required complete effective settings for persistent profile snapshots.
- Added populated S5 migration preservation, import commit-boundary, copy-import/metadata/default rollback, and explicit finalization-fault recovery coverage.
- Approved elevated verification resolved KI-006: restore and Debug/Release solution builds passed; deterministic Release tests passed 170/170. No new live inference or benchmark rerun.
- S5/S5.1/S5.2 are externally accepted. S5.2 technical debt is carried forward explicitly in `PROJECT_STATE.md`/`HANDOFF.md`; S7 was not started.

### Fixed (S5.1 - Persistence integrity corrections; pending external review)
- Added exclusive sidecar ownership for SQLite stores so initialization cannot recover a legitimately active turn owned by another live store; abandoned-turn recovery updates completion and conversation timestamps/revisions.
- Defined transactional begin/finalize/reset boundaries with revision validation, stale-instance rejection, active-turn protection, persistent configuration fidelity, and explicit recovery after persistence failure.
- Finalized early-disposed persistent streams as cancelled non-committed turns while preserving partial content/reasoning; incomplete assistant output is never promoted.
- Coordinated cancellation, reset, conversation disposal, and store disposal so new operations are rejected and owned synchronization/resources are released only after active operations drain.
- Distinguished SQLite busy/locked concurrency conflicts from actual constraint/transaction storage failures; added rollback/classification coverage.

### Verification (S5.1)
- Deterministic tests (Release, no-build): PASS, 157 passed / 0 failed (Core 35, Ollama 82, Benchmarks 15, Storage 25).
- Live S5.1 isolation/deletion check (actual, 2026-12-09, `qwen2.5:7b`, temporary SQLite DB): A prompt `Reply with the marker ALPHA-ISOLATED and no other marker.` produced `ALPHA-ISOLATED` (Completed, qwen2.5:7b, usage 34/6/40 prompt/completion/total); B prompt `Reply with the marker BETA-ISOLATED and no other marker.` produced `BETA-ISOLATED` (Completed, qwen2.5:7b, usage 35/6/41). Persisted titles/model/system metadata round-tripped; histories did not cross-contaminate; deleting B left A and made B not found. Existing S5 live evidence remains retained. No new model/full benchmark/Ollama stop.
- S5.1 remains pending external review; S6 was not started.

### Fixed (S5.2 - Final persistence consistency corrections; pending external review)
- Added per-conversation turn-owner admission so a restored instance sharing a store cannot recover or finalize another instance's live inference; owner release/restart remains the explicit abandonment boundary.
- Serialized begin/finalize/reset/delete/recovery mutations within the exclusive store owner, making active-turn checks and mutations atomic.
- Made successful database finalization authoritative: later reset/cancel cannot retroactively downgrade its result. Reset is a separate operation that waits for turn idle and then commits its own history clear.
- Added explicit `PersistenceFaulted` state and `PersistenceError` after both abandonment finalization and recovery fail; preserved evidence remains recoverable through `RecoverAsync`.
- Closed the disposal admission race by publishing the active CTS under the lifecycle admission lock; retained deferred resource disposal and post-dispose rejection.

### Verification (S5.2)
- Targeted storage regressions pass, including restore-during-live-inference ownership, authoritative reset/finalization, dual abandonment failure/recovery, disposal-after-admission, and serialized mutation behavior.
- Full deterministic Release suite: PASS, 160 passed / 0 failed (Core 35, Ollama 82, Benchmarks 15, Storage 28). Debug and Release solution builds: PASS, 0 errors; analyzer/style warnings remain.
- Existing S5/S5.1 live evidence retained; no new live inference, model installation, or benchmark rerun. S4.1 inspection evidence remains explicitly unavailable beyond the existing recorded entry.

### Added (S5 - Conversation persistence)
- Core persistence contracts: `IConversationStore`, `CreateConversationRequest`, `ConversationSummary`, `ConversationRecord`, `ConversationTurnRecord`, `ConversationStoreException`, `ConversationNotFoundException`, `ConversationConflictException`.
- `ConversationTurnOutcome.Interrupted` and `PersistenceFailed`.
- `LocalAI.Storage` (EF Core SQLite 10.0.16) with `SqliteConversationStore`, `ConversationContext`, `SqliteConversationStoreOptions`, design-time factory, and initial migration `20261209020357_InitialCreate`.
- Persistent `ChatConversation` paths: `CreateAsync`, `RestoreAsync`, `RenameAsync`, `ResetAsync`, `ConversationId`, `Title`, `IsPersistent`; `IDisposable` persistence gate.
- `LocalAI.Storage.Tests` covering store CRUD/turn lifecycle/recovery/reset plus persistent conversation create/restore/cancel/finalize-failure behavior and late-cancellation consistency during finalization.
- `.gitignore` entries for local SQLite database/WAL/SHM files.

### Changed (S5)
- Persistent user input is persisted before provider execution; assistant content is promoted only after successful DB finalization. DB finalization failure returns `PersistenceFailed` without adding assistant history.
- Persistent sync `Reset()` is rejected; callers must use `ResetAsync()`. Sync `Cancel()` remains supported and preserves persisted history.
- `InitializeAsync` recovers unfinished turns as `Interrupted`; migrations are applied automatically. No destructive reset or automatic replay.
- Restore rebuilds ordered history from all user messages plus only committed assistant messages; partial/failed evidence remains in turn records.
- Docs updated for storage architecture, dependency rules, privacy/at-rest limits, roadmap/status, and verification.

### Verification (S5)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing Release analyzer warnings remain).
- Tests (deterministic, Release, `--filter "Category!=Live"`): PASS 146/0
  - `LocalAI.Core.Tests`: 35 passed
  - `LocalAI.Providers.Ollama.Tests`: 82 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
  - `LocalAI.Storage.Tests`: 14 passed
- Live `qwen2.5:7b` (actual, 2026-12-09, local Ollama, temporary SQLite DB/temp harness not committed): ready health; two persisted completed turns (`stored`, `ORCHID`); rename persisted; new store/provider restored system + two exchanges; third turn recalled `ORCHID`; unfinished turn recovered as `Interrupted` without assistant commit; list returned one conversation with four turns. No model installs, no Ollama stop, no full benchmark rerun.

### Deviations / limitations (S5)
- `.NET 10` SDK not system-installed; used local `.dotnet/` SDK (KI-001).
- SQLite is local-only but not encrypted at rest; local machine/account protection is the current boundary. No secure forensic deletion claim.
- Generated migration analyzer warnings are suppressed in the generated file; pre-existing test/analyzer warnings remain.
- S5 pending external review (no self-approval); S6 not started.

### Added (S0 - Foundation, externally accepted)
- Initial solution `LocalAI.Toolkit.sln` with projects: `LocalAI.Core`, `LocalAI.Providers.Ollama`, `LocalAI.Chat.Wpf`, `LocalAI.Standalone`, `LocalAI.SampleHost`, `LocalAI.Core.Tests`, `LocalAI.Providers.Ollama.Tests`.
- Centralized build config: `global.json` (pins .NET 10 SDK 10.0.100), `Directory.Build.props`, `Directory.Packages.props`, `.editorconfig`.
- Minimal WPF shells for Standalone ("LocalAI Toolkit — Standalone") and Sample Host ("LocalAI Toolkit — Sample Host").
- Placeholder embeddable `ChatControl` in `LocalAI.Chat.Wpf`.
- Architecture dependency tests.
- Governance/documentation: `AGENTS.md`, `README.md`, `docs/*` (charter, requirements, architecture, roadmap, project state, decisions, known issues, testing, changelog).
- `.gitignore` updated to exclude local `.dotnet/` SDK install.

### Changed (S0.1 - External review reconciliation)
- Recorded default development model `qwen2.5:7b` (configurable) and Ollama `0.40.21` baseline (`http://127.0.0.1:11434`, `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1, streaming when implemented).
- Recorded target hardware (i3-1215U, 16 GB RAM, CPU inference) and measured baseline (5.1 GB allocation; cold 49.33s/3.27 tok/s; warm 14.40s/5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue). Not production-qualified.
- Documented local-first, remote-capable policy (configurable endpoints; no required cloud/automatic external transfer/remote infrastructure/commercial provider implementation; remote use requires explicit authorization and future security controls).
- S2 clarified as automated benchmarking; further manual model selection deferred.
- Documented accepted `.sln` format, local SDK workaround (D-002), and omitted optional CI property (D-007).
- Corrected README/TESTING PowerShell/Markdown formatting.
- KI-002 resolved by user-confirmed desktop launch verification of both WPF shells.

### Added (S1 - Provider abstraction / Ollama connectivity, conditionally accepted)
- Core provider-agnostic contracts/models: `IChatProvider`, `ChatRequest`, `ChatMessage`/`ChatRole`, `ChatRequestOptions`, `ChatResponse`/`ChatCompletionStatus`, `UsageMetrics`, `TimingMetrics`, `ModelInfo`, `AiProviderException`.
- `OllamaChatProvider` (HttpClient) implementing Core: `POST /api/chat` (`stream=false`), `GET /api/tags`, model availability check, configurable endpoint/model/options, ordered message mapping, keep-alive/temperature/context/max-token options, response/metrics mapping, cancellation propagation, basic HTTP/connection/malformed/incomplete/missing-model handling.
- Security controls: loopback-only endpoint enforcement (constructor + per request), redirect rejection/no-follow.
- Deterministic mocked-HTTP unit tests + opt-in live Ollama smoke tests (`Category=Live`, `LOCALAI_RUN_LIVE_TESTS=1`).

### Fixed (S1.1 - External review corrections, pending external review)
- **S1-R01 Transport security:** production constructor no longer accepts handler injection (internal test seam only, `InternalsVisibleTo`); endpoint validation rejects credentials/unsupported schemes/ambiguous/remote hosts; loopback allowlist covers localhost/127.0.0.1/::1; redirects rejected; system proxy disabled.
- **S1-R02 Concurrency:** configurable per-instance `MaxConcurrency` (default 1) enforced with cancellation-aware `SemaphoreSlim` gate; released on success/failure/cancellation. Shared runtime-wide scheduling deferred.
- **S1-R03 Option precedence:** request options override provider defaults; provider defaults override toolkit baseline; `ChatRequestOptions` fields nullable to avoid baseline shadowing.
- **S1-R04 Live test accounting:** live tests converted to `[SkippableFact]` (skipped unless `LOCALAI_RUN_LIVE_TESTS=1`); default runs use `--filter Category!=Live`.
- **S1-R05 Live verification (executed):** models discovered included `qwen2.5:7b`,`gemma3:1b`. Smoke (`qwen2.5:7b`, temp 0.1, ctx 4096, keep_alive 15m, max_tokens 64): content=`Local AI operational.` exact_match=true; status=Completed; finish=stop; prompt_tokens=37; completion_tokens=5; total_ms=1250.3294; eval_ms=1040.53; tokens/sec=4.805. Load/prompt-eval ms not reported by provider on warm run (separate colder run observed total 22017.5181ms/load 20568.8354ms). Cancellation test passed (1ms CTS, OperationCanceledException). Not a benchmark.
- **S1-R06/R07 Response/error handling:** missing/null/invalid model inventory now throws consistent `AiProviderException`; null/invalid model entries rejected; error extraction tolerates JSON arrays/primitives/null/non-JSON bodies.
- **S1-R08 Reasoning preservation:** added optional `ChatResponse.ReasoningContent` (mapped from Ollama `thinking`/`reasoning`) kept separate from `Content`.
- **Docs:** corrected historical baseline keep_alive record to 5m (measurement) vs current default 15m; updated README headless usage with disposal; documented concurrency scope and option precedence.

### Notes
- No streaming, functional chat UI, persistence, profiles, agents, tools, structured output, or benchmark harness.
- Length-limited output is mapped as `LengthLimited` (not successful natural completion).
- S1.1 status: implemented, pending external review.

## [Unreleased] - S2.1

### Added (S2.1)
- docs/benchmarks/2026-12-08-s2.1-qwen2.5-7b-warm-summary.md sanitized representative summary (raw JSON/CSV remain gitignored).
- Unsupported-case fixture entry (streaming-ttft) recorded as explicit unsupported (not executed).

### Changed (S2.1)
- Benchmark CLI exit semantics: 0 executed (incl. model-quality failures), 1 infrastructure/execution failure, 2 invalid config, 130 cancelled.
- Result classification separated (transport/generation/automated validation/manual review/disposition); timeouts/infra failures/cancellation are not model-quality passes.
- Execution state records requested mode + observed residency evidence; warmups excluded from measured stats; failed warmup does not establish warm state.
- Aggregation reports per-category counts/rates with explicit eligible denominators; successful vs failed/timeout latency separated.
- Report artifacts include unique run ID and no-overwrite protection.

### Fixed (S2.1)
- Ollama diagnostics hardened to loopback-only/no-redirect/no-proxy/no-credentials/no public handler injection; caller cancellation not swallowed.
- Provider/diagnostics resource disposal in CLI execution path; README disposal example corrected.
- CLI/fixture validation rejects incompatible warm+keep_alive=0, empty/invalid inputs.
- Benchmark report persistence attempted before failure exit where practical.

### Verification (S2.1)
- Debug build: PASS (dotnet build LocalAI.Toolkit.sln -c Debug --no-restore, local .NET SDK 10.0.100).
- Release build: PASS (dotnet build LocalAI.Toolkit.sln -c Release --no-restore).
- Deterministic tests: PASS (Core 7, Ollama 35 Category!=Live, Benchmarks 10; total 52 passed / 0 failed).
- Live compact benchmark (actual, qwen2.5:7b, warm, 1 warmup + 2 measured reps): 15 measured runs, 14 transport ok, 12 completed, 10 task pass / 2 task fail / 2 manual review / 1 unsupported / 0 unevaluated / 0 infra / 0 cancelled / 0 timeout. See docs/benchmarks/2026-12-08-s2.1-qwen2.5-7b-warm-summary.md.
- Live cold probe (actual): verified-cold, load 11287.1309ms, total 12860.3871ms, 4.735 tok/s, pass.
- Infra checks (actual): unavailable endpoint -> exit 1 + timed-out unevaluated persisted; missing model -> exit 1 + infrastructure failure persisted.

### Deviations
- .NET 10 SDK not system-installed; used local .dotnet/ SDK (KI-001).
- Full solution dotnet test --filter Category!=Live not rerun as a single command after final S2.1 code edit; component projects were rerun (counts above).

### Known issues / deferred
- S2.1 pending external review.
- Provider lifecycle/timeout/runtime-wide concurrency hardening deferred (S3+).
- Streaming/TTFT, native schema/tool-calling, remote inference, agent eval, auto model routing deferred.

## [Unreleased] - S2.2

### Fixed (S2.2)
- Residency evidence observed immediately before each measured inference request (no stale reuse). Cold prep/verify runs per measured cold repetition; warmup success does not establish measured-run residency.
- Unsupported cases do not trigger probe/cold prep/inference/unload and are recorded as explicit unsupported runs.
- Performance aggregates separated by observed residency state; category quality denominators remain explicit.
- Partial completed run records preserved on cancellation/unexpected execution failure; report persisted before exit where practical; user cancellation retains exit code 130.
- Benchmark artifact writes use atomic no-overwrite creation (`FileMode.CreateNew`).

### Changed (S2.2)
- `CaseSummary` now includes `ObservedResidencyState`; warmups remain excluded from measured aggregates.
- Docs reconciled: README stale S1.1 status corrected; ROADMAP marks S1/S1.1 accepted and S3 as provider hardening; PROJECT_STATE clarifies S2.1/S2.2 status and historical residency evidence.

### Verification (S2.2)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`) with pre-existing analyzer warnings (CA2000/CA1515/CA1812/CA1707/xUnit1031) and no errors.
- Tests (deterministic): PASS
  - `LocalAI.Core.Tests`: 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`--filter "Category!=Live"`): 35 passed
  - `LocalAI.Benchmarks.Tests`: 13 passed
- Live `qwen2.5:7b` `exact-echo` (actual, 2026-12-08, local Ollama, no full quality-suite rerun, no additional models; temp output not committed):
  - Warm (`--mode warm --warmups 0 --repetitions 2`): 2/2 measured pass. Rep1 observed=`not-loaded` (evidence: `/api/ps` before measured warm run), load 18029.1347ms, wall 22548.2431ms. Rep2 observed=`loaded`, load 35.7574ms, wall 2685.2517ms.
  - Cold verified (`--mode cold --verify-cold --warmups 0 --repetitions 1`): 1/1 pass, observed=`verified-cold` (evidence: model not listed in `/api/ps` after unload), load 10177.8635ms, wall 14580.4ms.
  - Cold batch deviation (`--mode cold --verify-cold --warmups 0 --repetitions 2`): 2/2 task pass but only rep1 verified-cold (rep2 observed=`unverified`, "model still listed in /api/ps after unload", load 37.3843ms). Not counted as verified-cold evidence; requirement met by verified batch rep1 + verified extra single-rep run.

### Deviations
- .NET 10 SDK not system-installed; used local `.dotnet/` SDK (KI-001).
- Full solution `dotnet test --filter Category!=Live` not rerun as a single command in S2.2; affected/component projects were rerun (counts above).
- Pre-existing analyzer warnings remain (not introduced by S2.2): CA2000/CA1515/CA1812 in `OllamaDiagnostics`/tests, xUnit1031 in Core tests.

### Known issues / deferred
- S2.2 pending external review.
- Provider lifecycle/timeout/runtime-wide concurrency hardening deferred (S3+).
- Streaming/TTFT, native schema/tool-calling, remote inference, agent eval, auto model routing deferred.

## [Unreleased] - S3

### Added (S3)
- Provider-neutral reliability contracts: `AiProviderErrorCategory`, `AiProviderException` classification fields, `ProviderHealthStatus`, `ProviderOperationDiagnostic`, and `IChatProvider.CheckHealthAsync()`.
- `OllamaOptions` validation and bounded deadlines: `InferenceTimeout` (default 180s) and `HealthTimeout` (default 10s).

### Changed (S3)
- `IChatProvider` now includes `CheckHealthAsync` and inherits `IDisposable` for explicit lifecycle management.
- Ollama provider enforces config/request validation before network execution, preserves request > provider-default > toolkit-default precedence, applies queue-inclusive inference deadlines, keeps caller-cancellation precedence, and emits minimal structured operation diagnostics (no prompt/response content).
- Benchmark harness adapted for revised provider contracts/deadline semantics only; S2 result/artifact semantics preserved. Benchmark default timeout aligned to 180s.

### Fixed (S3)
- Safe provider disposal: idempotent dispose, reject-after-dispose, in-flight cancellation/disposal classification, and gate/resource release safety.
- Classified provider failures (config/request/model-unavailable/transport/runtime/malformed/timeout/cancelled/disposed) without collapsing timeouts/cancellation into model-quality failures.

### Verification (S3)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`) with pre-existing analyzer warnings (CA1707/CA2000/CA1515/CA1812/CA1869/IDE0011/xUnit1031 etc.) and no errors.
- Tests (deterministic): PASS
  - `LocalAI.Core.Tests` (Release): 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`Category!=Live`, Release): 48 passed
  - `LocalAI.Benchmarks.Tests` (Release): 13 passed
- Live `qwen2.5:7b` (actual, 2026-12-08, local Ollama, targeted S3 checks): health/readiness ready (0.40.21). Exact-echo completed (`Local AI operational.`). Missing-model readiness reported reachable/not-available/not-ready. Unavailable endpoint classified timeout/unreachable. Bounded 1ms inference deadline classified timeout. Caller 1ms cancellation raised `TaskCanceledException` (precedence preserved). No Ollama stop/unrelated-model changes.

### Deviations
- .NET 10 SDK not system-installed; used local `.dotnet/` SDK (KI-001).
- Full solution `dotnet test --filter Category!=Live` not rerun as a single command in S3; affected/component projects were rerun (counts above).
- Pre-existing analyzer warnings remain; no non-lifecycle warning cleanup outside S3-touched code.

### Known issues / deferred
- S3: externally accepted (recorded in `docs/PROJECT_STATE.md`).
- Runtime-wide concurrency scheduling across provider instances deferred.
- Cold unload verification remains best-effort (`/api/ps`) and can be unverified when model remains listed.
- Streaming/TTFT, functional UI, persistence, profiles, structured output enforcement, tools/agents, remote inference, auto retries/routing, new model installs deferred.

## [Unreleased] - S3.1

### Fixed (S3.1 - external review corrections)
- **R01 exception classification:** reordered provider catch clauses so `ObjectDisposedException`/provider-owned disposal paths are classified as `Disposed` instead of being swallowed by the generic catch, and added missing disposal handling in health checks. Caller cancellation keeps precedence. No raw `ObjectDisposedException` escapes provider-owned lifecycle races.
- **R02 lifecycle integrity:** replaced immediate resource disposal with admission-counted deferred disposal (`_activeOperations`/`_resourcesDisposed` under `_lifecycleLock`). Operations admitted before disposal complete deterministically with `Disposed`; post-dispose calls are rejected; the concurrency gate/HTTP resources are released only after the last active operation ends. Idempotent disposal preserved. Replaced permissive lifecycle assertions with exact `Disposed` expectations and added concurrency/cancellation-disposal tests.
- **R03 health semantics:** health checks now use one overall deadline and one gate acquisition, fetching version and inventory via internal helpers. Version success preserves reachability when inventory fails/times out (`IsModelAvailable` is tri-state; `null` = unknown); missing model reports `ModelUnavailable`; malformed/absent version no longer silently establishes runtime identity (`MalformedResponse`).
- **R04 benchmark timeout semantics:** provider/deadline timeouts no longer set the caller-cancellation flag. Timeouts are recorded as `TimedOut=true`, `Cancelled=false`, disposition `TimedOut`; infrastructure exit code 1 vs caller cancellation 130 and continuation/persisted results are preserved and tested.
- **R05 diagnostics:** chat diagnostics distinguish natural completion (`completed`), truncation (`length-limited`), failed generation (`failed`), and errors via `ErrorCategory`; diagnostics cannot affect inference results and never log prompt/response content.
- **R06 error contract consistency:** `ProviderHealthStatus`/`ProviderOperationDiagnostic` use `AiProviderErrorCategory?`; enums serialize as readable strings (`JsonStringEnumConverter`); `ProviderOperationDiagnostic` records `CompletionStatus`. Consumers/tests/docs updated.
- **R07 docs/encoding:** repaired mojibake em dashes in `CHANGELOG.md`/`ARCHITECTURE.md`; documented exact lifecycle/health/diagnostic semantics. Historical benchmark evidence preserved.

### Verification (S3.1)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`) with pre-existing analyzer warnings and no errors.
- Tests (deterministic, Release): PASS
  - `LocalAI.Core.Tests`: 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`Category!=Live`): 57 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
- Live `qwen2.5:7b` (actual, 2026-12-08, local Ollama, targeted S3.1 checks): ready health reachable+available+ready (version `0.40.21`); missing-model health reachable/not-available/not-ready with `ModelUnavailable`; exact-echo completed (`Local AI operational.`); 1ms inference deadline classified `Timeout`; 1ms caller cancellation raised `TaskCanceledException` (caller precedence). No model installs, no Ollama stop, no full benchmark rerun.

### Deviations
- .NET 10 SDK not system-installed; used local `.dotnet/` SDK (KI-001).
- Full solution `dotnet test --filter Category!=Live` run per affected project rather than as one solution command; counts above.
- Pre-existing analyzer warnings remain; no unrelated cleanup outside S3.1-touched code.

### Known issues / deferred
- S3.1: externally accepted (recorded in `docs/PROJECT_STATE.md`; baseline commit `c3e4af6`).
- Runtime-wide concurrency scheduling across provider instances deferred.
- Cold unload verification remains best-effort (`/api/ps`) (KI-003).
- Functional UI, persistence, profiles, structured output enforcement, tools/agents, remote inference, auto retries/routing, new model installs deferred.

## [Unreleased] - S4

### Added (S4)
- Provider-independent streaming contract `IStreamingChatProvider : IChatProvider` with `StreamChatAsync` returning `IAsyncEnumerable<ChatStreamEvent>` (`ChatStreamDelta` content/reasoning; `ChatStreamCompleted` model/status/finish/usage/timing). Non-streaming `IChatProvider` unchanged.
- Reusable in-memory conversation in `LocalAI.Core.Conversation`: `ChatConversation` (`StreamAsync`/`SendAsync`, `State`, `IsStreaming`, `History`, `Reset`), `ConversationOptions`, `ConversationStreamUpdate` (`ConversationDelta`/`ConversationTurnCompleted`), `ConversationTurnResult`, `ConversationTurnOutcome`, `ConversationClientMetrics`, `ConversationState`.
- Ollama streaming via `/api/chat` NDJSON (`stream=true`): incremental content/reasoning, provider-error/malformed/EOF classification, terminal on `done`, usage/timing mapping.
- Deterministic tests: Core conversation (15) and Ollama streaming (20), plus gated-stream helper for incremental-delivery proof.
- `docs/HANDOFF.md` and `AGENTS.md` persistent-context/handoff governance; README handoff link and S4 headless usage.
- Decisions D-024 (handoff governance), D-025 (streaming contract), D-026 (conversation history/metrics), D-027 (stream lifecycle/disposal semantics).

### Changed (S4)
- Provider streaming validates eagerly but acquires admission/gate/HTTP/deadline only during enumeration (lazy), holding resources until enumeration ends or disposes; inference deadline spans queue + stream; caller-cancellation precedence preserved.
- Early enumeration disposal releases the gate and emits a single `early-exit` diagnostic; all stream failures/cancellations emit exactly one terminal `chat-stream` diagnostic (no prompt/response content).
- `OllamaChatProvider.DisposeResources` now disposes the owned disposal `CancellationTokenSource` after admission reaches zero (supersedes the S3.1 note that it was intentionally not disposed; disposal remains admission-safe/idempotent).
- S4 docs updated across ARCHITECTURE/REQUIREMENTS/ROADMAP/PROJECT_STATE/TESTING/README; S3/S3.1 recorded as externally accepted.

### Verification (S4)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing analyzer warnings remain in Release).
- Tests (deterministic, Release, `--filter "Category!=Live"`): PASS 114/0
  - `LocalAI.Core.Tests`: 22 passed
  - `LocalAI.Providers.Ollama.Tests`: 77 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
- Live `qwen2.5:7b` (actual, 2026-12-08, local Ollama, temp harness not committed): ready health; streamed exact-echo completed (`Local AI operational.`, finish=stop; first-content 15753ms / total 16794ms); follow-up recalled phrase via committed history (promptTokens=77, 4111ms); caller cancellation after first content → `Cancelled` (user retained, assistant not committed; provider `chat-stream`/`cancelled`); subsequent conversation completed (`recovered`). Reasoning separation deterministic only; no model installs, no Ollama stop, no full benchmark rerun; server-side cancellation not claimed.

### Deviations
- .NET 10 SDK not system-installed; used local `.dotnet/` SDK (KI-001).
- Full solution `dotnet test --filter Category!=Live` run as a single command in S4 (counts above).
- Release build retains pre-existing analyzer warnings (e.g., CA1707 test naming); no unrelated cleanup.
- Live baseline model (`qwen2.5:7b`) did not exercise the reasoning-delta path; covered by deterministic fake-provider tests (KI-004).

### Known issues / deferred
- S4 conditionally accepted; S4.1 review corrections implemented and pending external review (no self-approval); S5 not started.
- Streaming reasoning live path unverified with baseline model (KI-004).
- Server-side Ollama cancellation not claimed beyond client/transport cancellation.
- Cold unload verification remains best-effort (`/api/ps`) (KI-003).
- Streaming UI, persistence (S5), profiles, structured output enforcement, tools/agents, remote inference, auto retries/routing, new model installs deferred.

## [Unreleased] - S4.1

### Fixed (S4.1 - S4 review corrections R01-R06)
- R01: Added `[EnumeratorCancellation]` to provider/conversation async iterators; method tokens and `GetAsyncEnumerator`/`WithCancellation` tokens combine, with caller cancellation precedence.
- R02: Conversation disposes the provider enumerator and classifies cleanup failures before finalizing state; cleanup failure downgrades successful outcomes and prevents an assistant commit, restores idle state, and allows a subsequent turn.
- R03: Provider enumeration resources are released and provider errors captured before conversation finalization and terminal publication; consumers stopping at the terminal do not trigger duplicate disposal/terminal results.
- R04: Commit is decided once under the conversation lock using turn version and turn cancellation; late `Reset()`/`Cancel()` invalidates completion as `Cancelled` without committing.
- R05: Added public `ChatConversation.Cancel()` (cancels only the active turn, preserves history, safe/idempotent when idle); no UI dependency.
- Lifecycle regression: `OllamaChatProvider.Dispose()` now cancels owned work and waits for cancellation signaling to complete before disposing the owned CTS/resources; added deterministic regression coverage using the disposal token.

### Added (S4.1)
- Core conversation tests (`ConversationS41Tests`): R01 enumeration/combined cancellation, R02 cleanup-failure classification/recovery, R03 terminal ordering/early disposal, R04 reset/cancel boundary, R05 cancel semantics.
- Ollama tests (`OllamaChatProviderS41Tests`): enumeration-token cancellation, combined tokens, pre-canceled caller precedence over deadline, and owned-CTS disposal regression.
- Decision D-028.

### Verification (S4.1)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`, local .NET 10 SDK 10.0.100).
- Build: PASS Debug/Release (`dotnet build -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing analyzer warnings remain).
- Tests (deterministic, Release, `--filter "Category!=Live"`): PASS 132/0
  - `LocalAI.Core.Tests`: 35 passed
  - `LocalAI.Providers.Ollama.Tests`: 82 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
- Live `qwen2.5:7b` R06 inspection-summary (actual, 2026-12-09, local Ollama, temp harness not committed): health ready (version `0.40.21`, model available); streaming completed/committed (`finish=stop`; promptTokens=134, completionTokens=45; first-content 24393ms / total 35854ms; load 13041ms). Output included 3 bullets with Reason, Observations, Result, Breaker 12, and "Further electrical evaluation is needed before repair"; no dates or code-compliance claim observed. Manual review limitation remains for observation-vs-conclusion/completeness; reasoning not exercised (KI-004). No model installs, no Ollama stop, no full benchmark rerun.

### Known issues / deferred (S4.1)
- S4.1 pending external review (no self-approval); S5 not started.
- Streaming reasoning live path still unverified with baseline model (KI-004).
- Server-side Ollama cancellation not claimed beyond client/transport cancellation.
- Cold unload verification remains best-effort (`/api/ps`) (KI-003).
- Streaming UI, persistence (S5), profiles, structured output enforcement, tools/agents, remote inference, auto retries/routing, new model installs deferred.
# S7 - Functional reusable WPF chat interface (pending external review)

- Closed Phase A model-resolution and faulted-owner lifecycle corrections.
- Replaced the placeholder WPF control with an embeddable MVVM streaming surface.
- Added cancellation, recovery, profile selection, persistent restoration, state/error display, and host-owned provider/store composition.
- Added deterministic WPF ViewModel coverage and retained prior persistence/profile regressions.
# S7.1 - Functional WPF acceptance corrections (pending external review)

- Corrected WPF host startup by supplying complete validated Ollama options.
- Added asynchronous profile replacement, lifecycle admission/disposal coordination, cancellation/incomplete-response feedback, provider/model readiness, and usage/timing display.
- Added deterministic profile snapshot coverage; actual desktop evidence is recorded in `docs/TESTING.md`.
# S7.2 - Final WPF lifecycle corrections (pending external review)

- Coordinated initialization, send, profile replacement, recovery, reset, and shutdown through shared operation admission; repeated disposal now awaits one shutdown completion and does not admit work after disposal.
- Preserved restored profile provenance, checked availability for the actual selected model, marked failed/cancelled output incomplete, and synchronized persistent owner release with store mutations.
- Corrected source Ollama defaults, including max output 2048 and the configurable default inference deadline of 600 seconds; explicit timeout overrides and timeout/cancellation classification remain intact.
- Added focused lifecycle/default regression coverage. No S8 functionality was started.

### S8.6 - Final standalone corrections (pending external review)

- Replaced the full-width message Copy button with a compact fixed-size ellipsis action and native WPF context menu; complete message copy, selection, and Ctrl+C remain available.
- Synchronized persistent turn evidence across finalization, restore, reset, and recovery, and rejected late dispatched content/reasoning from cancelled generations.
- Corrected standalone deletion and rejected-navigation handling so active identity is preserved before commit and never retains a committed deleted conversation.
- Verification: Debug/Release builds passed with 0 errors and deterministic tests passed 218/218. Release Standalone presentation and clipboard behavior were observed; desktop settings save/restart was not rerun.

### S8.6.1 - Management commit boundary closure (pending external review)

- Kept deletion replacement publication and cleanup under the shared operation lease, including safe disposal of unpublished replacements.
- Added explicit post-persistence deletion failure classification; collection refresh no longer serves as commit evidence.
- Restored rejected navigation from the actual active conversation ID while suppressing recursive selection events.
- Added controlled management regressions. Debug/Release builds passed with 0 errors and deterministic tests passed 220/220.

#### Message action styling addendum

- Refined the reusable message action into a transparent, fixed-size three-dot Grid overlay anchored in the bubble header. Text wrapping retains the available body width; hover/focus feedback and the existing native context menu remain intact.

### S9 - Host context injection (pending external review)

- Added provider-neutral host context contracts with stable identity, provenance, scope, deterministic order, immutable snapshots, and validated character budgets.
- Added explicit conversation replacement/removal and request-scoped composition. Context is untrusted user-role reference data, excluded from persistent history and restored inference, and captured immutably for in-flight requests.
- Added WPF host APIs and a synthetic SampleHost HOST_ALPHA/HOST_BETA demonstration.
- Approved elevated restore, Debug/Release builds, and deterministic Release tests passed 227/227. No S10 work started.

### S9.1 - Host context integrity (pending external review)

- Enforced rendered character budgets over complete structured context framing and combined conversation/request context; invalid entries and reserved delimiters are rejected or escaped deterministically.
- Added explicit WPF request-scoped send integration while preserving ordinary UI send behavior and shared operation ownership.
- Documented transient payload versus persisted/replayed derived assistant information and added cancellation/recovery, persistence, validation, and WPF regressions.
- Deterministic Release verification passed 232/232. Release SampleHost completed HOST_ALPHA (`00:01:16.3345565`, 315 displayed tokens) and HOST_BETA (`00:00:25.8896157`, 350 displayed tokens) checks with qwen2.5:7b. The Beta prompt was manually submitted twice as `What is the current project marker?What is the current project marker?`; the GUI does not expose raw request arrays, so exact composition remains covered by deterministic capture tests.
# S8 - Standalone application management (pending external review)

- Replaced the minimal Standalone window with a resizable conversation-management shell: recent conversation sidebar, title search, open/new/rename/delete actions with confirmation, active-chat restoration, and the existing reusable `ChatControl` as the main surface.
- Added host-owned profile management for create/edit/duplicate/delete/default/import/export, revision display, validated inference fields, and an optional synthetic inspection profile template. Existing conversation snapshots remain storage-owned and immutable.
- Added persistent application-local JSON settings for loopback Ollama endpoint, model, deadlines, and inference defaults. Settings are validated and restart-gated; no remote inference or provider logic moved into UI.
- Added deterministic settings/default round-trip tests. S8 remains pending external review.
# S12.1 - Independent host integration integrity

- Hardened SampleHost project context with stable project identity, marker, current observation revision, and untrusted conversation-scoped context.
- Coordinated conversation restoration, context assignment, and active-project publication under one borrowed shared operation lease; ChatViewModel refreshes host context under that lease before send.
- Added review proposal identity/source/execution metadata, stale-source invalidation, explicit cancellation, recovery, and acceptance checks that preserve original observations.
- Added dedicated SampleHost SQLite/identity storage and stable restart mappings without touching Standalone data. Malformed identity indexes rebuild without destructive reset.
- Added focused behavioral regressions for context freshness, stale acceptance, identity restoration, cancellation/recovery, project isolation, and validated review handling.
