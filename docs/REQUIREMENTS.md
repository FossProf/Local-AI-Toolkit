# Requirements - LocalAI Toolkit

Status legend: **[C]** current slice scope / implemented foundation, **[F]** future slice.

## Functional

### Core / abstraction
- **FR-01 [C/S1]** Provide provider-independent abstractions for chat/request execution in `LocalAI.Core` (`IChatProvider`, request/response/message/options/metrics contracts).
- **FR-02 [C/S1-S3]** Support Ollama as the initial provider via `LocalAI.Providers.Ollama` (baseline Ollama 0.40.21; default endpoint `http://127.0.0.1:11434`, configurable; loopback-only).
- **FR-03 [C/S1-S3]** Support default development model `qwen2.5:7b` (configurable). Baseline defaults: `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1, inference deadline 180s, health/discovery deadline 10s.
- **FR-04 [C/S4]** Support provider-independent streaming responses (incremental `IAsyncEnumerable` content/reasoning, terminal status/usage/timing) and reusable in-memory conversation orchestration in `LocalAI.Core`, headless only. Non-streaming `IChatProvider` remains supported; streaming UI is future (FR-23).
- **FR-05 [C/S3]** Support cancellation of in-flight requests (CancellationToken propagation) with caller-cancellation precedence over deadlines, bounded timeouts, provider-neutral error classification, and safe disposal/lifecycle behavior.
- **FR-05a [C/S3]** Provide a minimal provider-neutral health/readiness contract (reachability, configured model availability, readiness, diagnostics) with no inference/model-load side effects.
- **FR-06 [C/S5]** Support local conversation persistence (SQLite create/list/restore/rename/delete, turn begin/finalize, interrupted-turn recovery) while preserving S4 commit/cancellation semantics. No automatic replay, synchronization, or remote transfer.
- **FR-07 [F/S6]** Support profiles (model/system prompt/parameters).
- **FR-08 [C/S9]** Support host-provided context injection through provider-neutral, scoped immutable request snapshots.
  - Injected payload is transient and never persisted as context; derived assistant information may be persisted and replayed. Context removal is not information erasure, and project isolation requires separate conversations.
  - Reject invalid or over-budget rendered context before persistence/inference; no silent truncation or prompt-injection immunity is claimed.
- **FR-09 [C/S10]** Support headless programmatic AI access through `LocalAI.Core.Headless`, with immutable stateless requests, profile/instruction resolution, scoped context, non-streaming and streaming execution, cancellation, typed outcomes, reasoning, usage, and timing. Streaming must dispose borrowed provider enumerators on every execution path before terminal publication, without disposing the borrowed provider. No implicit history or persistence.
- **FR-10 [C/S11]** Support stateless structured headless execution with explicit JSON Schema validation, raw response preservation, typed deserialization after validation, separate inference/validation outcomes, and explicit unsupported-provider behavior. Core remains provider-independent; Ollama may use native schema formatting.
- **FR-10a [C/S11.1]** Enforce the documented restricted JSON Schema 2020-12 subset recursively before provider execution, including numeric/string/array bounds, semantic enum/const equality, duplicate-property rejection, bounded validation depth/diagnostics, and explicit resource-limit outcomes without claiming full dialect compliance.
- **FR-11 [F/S13-16]** Support agent tools with permission enforcement and approval flow.
- **FR-11a [C/S13]** Define provider-neutral immutable tool metadata, invocation/result correlation, typed status/error, and future handler contracts. Provide independent host-owned registries with deterministic identifiers, duplicate rejection, existing restricted-schema validation, immutable discovery snapshots, and thread-safe lifecycle operations. Registration and classification do not authorize or execute tools.
- **FR-11b [C/S14]** Evaluate host-issued exact registration/scope grants and denials with immutable provider-neutral permission contracts. Deny by default; allow only read-only/analysis/proposal tools with an exact grant, return approval-required for authorized modification tools, and deny destructive/system-execution tools. Verify current registration identity and never trust model-supplied scope or authorization.
- **FR-11c [C/S15]** Provide an instance-scoped host approval lifecycle for current `ApprovalRequired` decisions, bound to exact invocation, registration, policy, and trusted scope identities. Support immutable pending/terminal snapshots, host resolution, deterministic expiry, invalidation, bounded previews, and non-executing future admission eligibility checks. No approval UI, persistence, or tool execution is included.
- **FR-12 [F/S17]** Support audit logging.
- **FR-13 [F/S18]** Support attachments.
- **FR-14 [F/S18+]** Support offline dictation (scope to be confirmed).

### UI / hosts
- **FR-20 [C/S0]** Provide an embeddable WPF chat control library (`LocalAI.Chat.Wpf`) with a launchable placeholder shell.
- **FR-21 [C/S0]** Provide a standalone WPF assistant host (`LocalAI.Standalone`).
- **FR-22 [C/S0]** Provide an independent sample host (`LocalAI.SampleHost`) consuming the same reusable libraries.
- **FR-23 [F/S4-8]** Provide functional chat UI (send/receive, history, streaming) in the embeddable control and standalone host.

### Packaging / integration
- **FR-30 [F/S20]** Package reusable libraries as NuGet packages.
- **FR-31 [F/S22]** Support FieldNote as first production integration.

## Nonfunctional
- **NFR-01 [C]** Target hardware: Windows 11, Intel i3-1215U, 16 GB RAM, CPU inference (integrated graphics).
- **NFR-02 [C]** Local-first, remote-capable architecture. Configurable endpoints; no required cloud services, no automatic external data transfer, no remote infrastructure, and no commercial provider implementation. Remote endpoint use requires explicit authorization and future security controls; S1 enforces loopback-only actual requests and rejects redirects.
- **NFR-03 [C]** .NET 10 LTS, C#, WPF, MVVM.
- **NFR-04 [C]** Reusable libraries are application-agnostic; no provider-specific logic in `LocalAI.Core` or `LocalAI.Chat.Wpf`.
- **NFR-05 [C]** No application-specific domain logic in reusable libraries.
- **NFR-06 [C]** Minimal dependencies; no unnecessary frameworks or placeholder abstractions.
- **NFR-07 [C]** No secrets, proprietary company data, or generated build artifacts in Git.
- **NFR-08 [C]** Deterministic builds, nullable enabled, implicit usings, centralized package versions.
- **NFR-09 [F]** Acceptable responsiveness on target hardware (validated by S2 benchmarks and ongoing measurement).
- **NFR-10 [C]** Testable modular architecture; meaningful automated tests.
- **NFR-11 [C/S5]** Persist conversations locally only. Database files remain outside Git, diagnostics remain content-free by default, and the documentation must not claim encryption-at-rest or secure forensic deletion. Storage implementation remains outside `LocalAI.Core`.
## S12 independent application integration

The SampleHost demonstration consumes public Core, Storage, provider, and reusable-chat contracts. It may contain synthetic application-bound project models and workflow state, but reusable libraries remain application-agnostic. Project conversations and context are isolated by identity; transient injected context is not persisted as a user turn. Structured review results are not application data until inference completion, schema validation, and typed deserialization succeed, and explicit accept/reject controls define the mutation boundary.
# S12.3 requirements closure

- Embedded host context must identify the current project and observation revision without becoming a privileged instruction or persisted user turn.
- Project transition must be atomic at the host operation boundary: restore conversation, assign current context, and publish active UI state under one shared lease.
- Review proposals must be freshness-checked against stable project identity, exact source snapshot/revision, and execution identity. Acceptance must preserve original observations and store only derived review data.
- SampleHost persistence must be isolated from Standalone persistence and use stable GUID identity rather than mutable names.

# S13 requirements closure

- Tool contracts are provider/UI/storage-independent and expose metadata only; no model-directed invocation, dispatcher, permission, approval, filesystem, or process capability is present.
- Each host creates and owns its own `ToolRegistry`; registrations are validated and immutable from callers' perspective, while discovery omits delegates, credentials, and unrestricted host state.
- Tool invocation contracts carry a stable tool identifier and correlation GUID, validated JSON arguments, cancellation, and structured typed results. Execution remains a future boundary.

# S16 requirements closure

- Tool handlers are host-bound to exact current registration identities; discovery never exposes delegates or host services.
- Execution admission rechecks registration, handler binding, permission, trusted scope, classification, and exact invocation fingerprint. Permission and approval are not model capabilities.
- Approval consumption is atomic, single-use, bounded by replay protection, and performed before handler invocation. Active execution ownership remains through handler cleanup; borrowed providers and host resources are not disposed by Core.
- Execution outcomes distinguish rejection, cancellation, timeout, handler failure, malformed result, successful invocation, and output-schema violation. Structured output validation is separate from inference/handler completion and uses the existing restricted schema validator.

# S16.1 requirements closure

- Current policy and trusted scope are supplied by a host-owned authorization authority; request context is correlation data only. Replacing either snapshot invalidates stale requests.
- Replay protection is shared across coordinators using one execution authority, reserves invocation and execution identities independently, is bounded without unsafe eviction, and fails closed at capacity.
- Admission is linearized before handler invocation. Approval consumption, handler binding, registration identity, permission, scope, and replay state are coordinated without executing handler code under locks.
- Cancellation/deadline outcomes have deterministic precedence and matching typed errors. Handler completion evidence is retained separately from final outcome, and sanitized diagnostics have bounded count, item length, and aggregate size.

# S16.2 requirements closure

- `ToolExecutionCoordinator` requires a non-null trusted `ToolExecutionAuthority`; there is no caller-authorized compatibility path.
- Authorization, registration, immutable handler binding, replay capacity/identity, approval consumption, and operation ownership are checked and committed under one shared admission gate. Replay reservations occur only after successful admission and are never rolled back.
- Handler rebinding is forbidden for a registration identity; stale bindings may be removed, and replacement requires a new registration identity. Handler code executes only after admission locks are released.
