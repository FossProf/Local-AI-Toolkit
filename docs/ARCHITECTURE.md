# Architecture - LocalAI Toolkit

## Module responsibilities

| Project | Target | Responsibility | References |
|---|---|---|---|
| `LocalAI.Core` | `net10.0` | Provider-, UI-, and storage-independent abstractions/contracts/models (chat request/response/messages/options/metrics, provider interfaces, streaming events, conversation orchestration, persistence contracts, structured validation, and tool contracts/registry). No provider/UI/storage/app deps. | (none) |
| `LocalAI.Providers.Ollama` | `net10.0` | Ollama implementation of Core abstractions; HTTP/local-runtime integration. | `LocalAI.Core` |
| `LocalAI.Storage` | `net10.0` | Local SQLite conversation persistence implementing Core persistence contracts. | `LocalAI.Core` |
| `LocalAI.Chat.Wpf` | `net10.0-windows` | Embeddable WPF chat control (MVVM). Consumes Core abstractions only. | `LocalAI.Core` |
| `LocalAI.Standalone` | `net10.0-windows` | Standalone assistant composition root / WPF executable. Wires provider + chat control. | `LocalAI.Chat.Wpf`, `LocalAI.Core`, `LocalAI.Providers.Ollama` |
| `LocalAI.SampleHost` | `net10.0-windows` | Independent sample WPF host demonstrating embedding; no dependency on Standalone. | `LocalAI.Chat.Wpf`, `LocalAI.Core`, `LocalAI.Providers.Ollama` |
| `LocalAI.Core.Tests` | `net10.0` | Unit/architecture tests for Core. | `LocalAI.Core` |
| `LocalAI.Providers.Ollama.Tests` | `net10.0` | Unit/architecture tests for Ollama provider (mocked HTTP + opt-in live smoke). | `LocalAI.Providers.Ollama`, `LocalAI.Core` |
| `LocalAI.Storage.Tests` | `net10.0` | SQLite persistence and persistent-conversation tests. | `LocalAI.Storage`, `LocalAI.Core` |

Future (when required): `LocalAI.Agent`, `LocalAI.Documents` - each added only at the slice that needs them, respecting the same dependency rules.

## Dependency rules (enforced by structure/tests)
- `LocalAI.Core` references no other solution project and has no provider/UI/storage framework deps.
- `LocalAI.Chat.Wpf` references only `LocalAI.Core` (no provider, no host, no storage).
- `LocalAI.Providers.*` reference only `LocalAI.Core`.
- `LocalAI.Storage` references only `LocalAI.Core`; EF Core/SQLite types stay out of Core.
- Hosts compose; reusable libraries do not reference hosts.
- No circular dependencies.
- No application-specific domain logic in reusable libraries.

## S13 tool boundary

`LocalAI.Core.Tools` defines immutable `ToolDefinition`, `ToolInvocationRequest`, `ValidatedToolInvocation`, `ToolInvocationResult`, typed status/error contracts, registration identities, and the future `IToolHandler` contract. `ToolRegistry` is explicitly host-owned and instance-scoped; registration validates bounded metadata and the existing restricted JSON Schema subset, uses absolute ordinal deterministic identifiers, rejects duplicates, and returns read-only metadata snapshots. Validated invocations are created only by registry validation, bind to both the originating registry and registration identity, and must pass current-registration verification before any future admission.

The registry does not expose handlers, delegates, credentials, or host services. Argument and result JSON are bounded and parsed using existing structured-schema/JSON semantics; result construction enforces nonempty correlation, valid status/error combinations, and valid bounded JSON when present. This validation is not authorization. Nothing in S13 dispatches tools, authorizes model-directed calls, persists tool data, performs filesystem/process operations, or injects tools into chat/headless requests. Permission enforcement, approval, execution, and audit boundaries remain future slices.

## S14 permission boundary

`ToolPermissionPolicy` is a host-issued immutable snapshot of exact registration-and-scope grants and explicit denials. `ToolPermissionEvaluationContext` carries the registry-validated invocation, a trusted host-supplied `ToolScopeIdentity`, and that policy; scope is never taken from model arguments or tool descriptions. `ToolPermissionEvaluator` is deterministic and stateless: it verifies registry ownership and current registration identity before applying explicit denial, classification, grant, and scope rules.

The decision matrix is: no grant or unauthorized scope = `Denied`; explicit denial = `Denied`; `ReadOnly`, `Analysis`, and `Proposal` with an exact grant = `Allowed`; `Modification` with an exact grant = `ApprovalRequired`; `Destructive` and `SystemExecution` = `Denied` regardless of grant; unknown classifications fail closed. Decisions carry policy ID, registration identity, scope, invocation ID, and a deterministic fingerprint of the exact validated arguments, so a decision cannot be reused for a different request sharing only an invocation GUID. Decisions are point-in-time evidence and future execution must recheck registration, current host policy, and trusted scope at admission. No evaluator result executes or authorizes model-directed calls. `ToolErrorCode.InvalidRequest` remains reserved for future request-construction failures and is not a permission grant or execution result.

## S15 approval boundary

`ToolApprovalCoordinator` is an instance-scoped, host-owned, thread-safe lifecycle for immutable approval request snapshots. A request can be created only from a fresh current `ApprovalRequired` decision. Its snapshot retains the exact validated invocation, argument fingerprint, registration identity, policy snapshot ID, trusted scope, display-only preview, creation/expiry timestamps, and terminal resolution identity/time.

The state machine is `Pending -> Approved|Rejected|Cancelled|Expired|Invalidated`. Terminal states cannot return to pending and concurrent resolution has one winner. On each lifecycle clock sample, the coordinator expires due pending records and marks due approved records ineligible, including records unrelated to the current operation. Approved records retain their historical resolution. Once observed, expiration remains in force across backward UTC adjustments. Publication, eligibility, and consumption check the exact deadline at their final boundary. Expiry is evaluated on operations using the injected `TimeProvider`, without a background timer.

Terminal records are retained only in a bounded in-memory window. `RemoveTerminalRequests` performs deterministic oldest-first cleanup; creation removes only the number of inactive records needed when capacity is full, and never evicts pending or unexpired approved requests. If no inactive record is available, creation is rejected without losing an active approval. Removed records are no longer eligible and snapshots already returned remain immutable. Duplicate pending or unexpired approved requests for the same invocation fingerprint, registration, policy snapshot, and trusted scope are rejected atomically. `CheckAdmission` only verifies future eligibility and performs no execution; atomic single-use consumption and execution admission remain S16 scope. Approval resolution is not exposed through tool discovery, and previews are not authorization evidence.

## S1/S1.1 public contracts (Core)
- `IChatProvider` (`ProviderId`, `SendChatAsync`, `ListModelsAsync`, `IsModelAvailableAsync`).
- `ChatRequest` (`Messages`, `Model?`, `Options?`), `ChatMessage` (`Role`, `Content`), `ChatRole`.
- `ChatRequestOptions` (Temperature, ContextWindow, MaxOutputTokens, KeepAlive) — nullable fields; unspecified values inherit provider defaults then toolkit baseline.
- `ChatResponse` (`Content`, `ReasoningContent?`, `Model`, `Status`, `FinishReason?`, `Usage?`, `Timing?`, `IsSuccess`).
- `ChatCompletionStatus` (`Completed`, `LengthLimited`, `Failed`); length-limited is not represented as successful natural completion.
- `UsageMetrics`, `TimingMetrics`, `ModelInfo`, `AiProviderException`.

## S1/S1.1 Ollama provider
- `OllamaChatProvider` implements `IChatProvider` over `HttpClient` (`/api/tags`, `/api/chat` with `stream=false`).
- `OllamaOptions` configures endpoint/model/defaults/max concurrency. Defaults: `http://127.0.0.1:11434`, `qwen2.5:7b`, temp 0.1, ctx 4096, keep_alive 15m, concurrency 1, stream false.
- Request option precedence: request override > provider configured default > toolkit baseline.
- Concurrency: per-provider-instance async gate (`MaxConcurrency`, default 1); cancellation-aware wait; released on success/failure/cancellation. Shared runtime-wide scheduling deferred.
- Maps ordered messages/options, response content, separate reasoning content (`thinking`/`reasoning`) when present, done_reason, token counts, duration metrics. Propagates cancellation.
- Error handling: HTTP/connection/malformed/incomplete/missing-model errors; invalid/missing model inventory rejected; error-body extraction tolerates JSON arrays/primitives/null/non-JSON.
- Security: loopback-only endpoint enforced (constructor + request); rejects credentials/unsupported schemes/ambiguous remote hosts; redirects rejected/not followed; system proxy disabled. No handler-injection production API (internal test seam only).

## Local runtime / baseline configuration
- Local-first, remote-capable by configuration. Default endpoint is local: `http://127.0.0.1:11434` (configurable). S1/S1.1 restrict actual requests to loopback until explicit authorization and future security controls exist.
- No required cloud services, no automatic external data transfer, no remote infrastructure, no commercial provider implementation.
- Provider baseline: Ollama `0.40.21`. Default development model: `qwen2.5:7b` (configurable).
- Target hardware: Windows 11, Intel i3-1215U, 16 GB RAM, CPU inference.
- Measured baseline (manual, pre-S1): 5.1 GB allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue. Keep-alive was 5m during that measurement; current development default is 15m. Not production-qualified. S2 retains automated benchmarking.

## Isolation & security boundaries
- Provider specifics isolated behind Core abstractions in provider projects.
- UI isolated in `LocalAI.Chat.Wpf`; headless consumers use Core only.
- Secrets/credentials never stored in repo; endpoints configured per-environment.
- Agent/tool execution (future) will be permission-gated and audited; boundaries defined before implementation.

## Build/config
- `global.json` pins .NET 10 SDK (`10.0.100`, latestFeature roll-forward).
- `Directory.Build.props` / `Directory.Packages.props` centralize settings and versions.
- Nullable + implicit usings enabled; deterministic builds.

## S2 Benchmark Harness

- `tools/LocalAI.Benchmarks` is a CLI harness; it depends on `LocalAI.Core` and uses `IChatProvider` for execution/evaluation.
- Provider-specific runtime diagnostics are isolated (`Diagnostics/OllamaDiagnostics`) and must obey the same loopback/no-redirect/no-proxy/no-credentials boundary as provider transport.
- Benchmark execution records requested mode vs observed residency evidence. Residency is observed immediately before each measured inference request; cold prep/verify runs per measured cold repetition; warmup success does not establish measured-run residency. Warmups are excluded from measured stats.
- Result model separates transport/generation/automated validation/manual review/final disposition. Unsupported cases are explicit, do not trigger probe/cold prep/inference/unload, and are excluded from quality denominators.
- Performance aggregates separate observed residency states (do not combine verified-cold/loaded/unknown). Category quality denominators remain explicit.
- Artifacts: JSON (full records + raw content), CSV, Markdown summary; filenames include UTC stamp + run ID; writes use atomic no-overwrite creation. Raw artifacts gitignored by default, sanitized summaries may be committed under `docs/benchmarks/`.
- Exit codes: 0 executed (incl. quality failures), 1 infra/execution failure, 2 invalid config, 130 cancelled. Partial completed run records are persisted before failure/cancellation exit where practical.
- No Core/WPF benchmark dependencies; no S3 UI/agent/storage work.

## S3 Provider hardening

- `IChatProvider` remains provider-neutral and now includes `CheckHealthAsync` and `IDisposable` (safe lifecycle boundary).
- Core error model: `AiProviderErrorCategory` + `AiProviderException` (category, transient flag, HTTP status/provider detail where useful). No secrets/raw prompts in diagnostics.
- `ProviderHealthStatus` is a minimal readiness contract (reachable, tri-state model availability, ready, version/endpoint/model/message/latency/UTC timestamp, typed error category). Health checks do not invoke inference, load/download models, or modify runtime state.
- `OllamaOptions` validates endpoint/model/defaults/concurrency/timeouts before use. Defaults preserved: loopback `http://127.0.0.1:11434`, `qwen2.5:7b`, temp 0.1, ctx 4096, max output 2048, keep_alive 15m, concurrency 1. Bounded deadlines are inference 600s and health/discovery 10s; explicit deadline overrides remain supported.
- Request precedence preserved: request > provider defaults > toolkit baseline. Invalid config/request rejected before network execution.
- Concurrency remains instance-level gate (default 1). Inference deadline includes queue wait; caller cancellation takes precedence. Timeouts/cancellations/disposal are classified distinctly, and caller cancellation is never reported as caller cancellation when only the provider deadline elapsed.
- Lifecycle: disposal is idempotent and admission-aware. New operations are rejected once disposal begins; operations already admitted complete deterministically with `Disposed`; the gate/HTTP resources are released after the last active operation ends.
- Health semantics: a single overall deadline with one gate acquisition. Version success establishes reachability even if model inventory discovery fails or times out. `IsModelAvailable` is tri-state (`true`/`false`/`null` where `null` means inventory unknown). Missing configured model reports `ModelUnavailable`; malformed/absent version responses report `MalformedResponse` and do not establish runtime identity.
- Minimal structured operational diagnostics emitted as JSON (`ProviderOperationDiagnostic`: correlation id, operation, model, queue/elapsed ms, outcome, error category, completion status, UTC timestamp). Chat outcomes distinguish `completed`, `length-limited`, `failed`, and error categories; no prompt/response content logged by default. Error categories serialize as readable strings.

## S4 Streaming and in-memory conversation

- Core streaming contract: `IStreamingChatProvider : IChatProvider` adds `StreamChatAsync(ChatRequest, CancellationToken)` returning `IAsyncEnumerable<ChatStreamEvent>`. `IChatProvider` (and therefore the S2 benchmark `IChatProvider` consumers) is unchanged; non-streaming behavior is preserved.
- Stream events: `ChatStreamDelta` (optional `Content`, optional `Reasoning`, kept separate) and `ChatStreamCompleted` (model, `ChatCompletionStatus`, finish reason, usage, timing; `IsSuccess` only for `Completed`). Terminal completion is emitted only when the provider reports natural/length-limited completion; errors, caller cancellation, deadlines, disposal, and premature EOF throw classified `AiProviderException` (EOF maps to `MalformedResponse`) rather than fabricating a terminal event.
- Provider lifecycle: `StreamChatAsync` validates eagerly (disposed/argument/request/model) and returns a lazy iterator. Admission, concurrency gate, HTTP response, and deadline are acquired only on first enumeration and held until enumeration completes or is disposed; unenumerated streams acquire nothing. Inference deadline includes queue wait; caller cancellation (method token or enumerator token via `[EnumeratorCancellation]`) retains precedence. Early disposal releases the gate and emits one terminal diagnostic with outcome `early-exit`. Disposal cancels owned work and waits for cancellation signaling to finish before disposing the owned CTS and resources.
- Resilience: incremental NDJSON records are parsed as they arrive (content and reasoning separately; empty fragments skipped). Malformed records, provider `error` records, premature EOF, HTTP failures, timeouts, cancellation, and provider disposal are classified consistently with S3/S3.1 and emit exactly one terminal diagnostic.
- Core conversation (reusable, UI-independent): `ChatConversation` maintains ordered in-memory history with an optional system instruction. User messages are committed at submission start (raw input preserved). Provider enumerator cleanup completes before the conversation finalizes state or publishes the terminal result; cleanup failures are classified and cannot produce a successful commit. The assistant message is committed once under the conversation lock only on `Completed` when the turn version still matches and the turn is not cancelled. Late `Reset()`/`Cancel()` invalidates completion as `Cancelled` without committing. Length-limited/failed/cancelled/error turns keep the user message and expose partial content without promoting it to history. `Reset()` clears history (restoring the system instruction) and cancels the active turn; `Cancel()` cancels only the active turn, preserves history, and is idempotent when idle. Overlapping submissions throw `InvalidOperationException`.
- Conversation results expose outcome, partial content/reasoning, committed assistant message, model/status/finish/usage/timing, typed error category/message, and client metrics: total elapsed (queue-inclusive) plus time-to-first content and time-to-first reasoning (fragment-level; no token-level claims).
- Provider diagnostics for streaming use operation `chat-stream` with one terminal outcome (`completed`/`length-limited`/`failed`/`cancelled`/`timeout`/`disposed`/`error`/`early-exit`), error category, completion status, and timing; no prompt/response content is logged by default.

## S5 Conversation persistence

- Core persistence boundary: `IConversationStore` plus `CreateConversationRequest`, `ConversationSummary`, `ConversationRecord`, `ConversationTurnRecord`, and typed store exceptions. No EF Core, SQLite, provider, or UI types cross into `LocalAI.Core`.
- `LocalAI.Storage` provides `SqliteConversationStore` using EF Core SQLite `10.0.16`. `SqliteConversationStoreOptions.DatabasePath` defaults to `%LOCALAPPDATA%\LocalAI Toolkit\conversations.db`; `InitializeAsync` creates the directory and applies migrations. There is no destructive reset/fallback.
- Schema: conversations store title, model, system instruction, JSON request options, and UTC created/updated timestamps. Turns store sequence, raw user input, outcome, committed assistant content, partial content/reasoning, model/completion/finish, JSON usage/timing/client metrics, typed error details, and UTC created/completed timestamps. Cascade delete; unique `(ConversationId, Sequence)`; filtered unique index permits at most one active turn per conversation.
- `ChatConversation.CreateAsync`/`RestoreAsync` are the persistent construction paths. Restore rebuilds ordered history from every turn's user message plus only committed assistant messages; partial/failed content remains evidence in turn records and is not replayed into provider history.
- Begin turn persists user input before provider execution. Finalize persists assistant/evidence data transactionally and updates conversation ordering. A finalization failure yields `ConversationTurnOutcome.PersistenceFailed` and does not promote assistant content to in-memory history. Cancelled/failed turns persist their evidence without a committed assistant message.
- A store exclusively owns its database for its lifetime through a sidecar file lock. Initialization can therefore recover only turns left by a previously released owner; a competing live store is rejected and cannot mark an active turn `Interrupted`. Recovery preserves user/partial evidence, sets the completion timestamp, increments the conversation revision, and updates `UpdatedAtUtc`.
- The deterministic commit boundary is: begin transactionally persists the exact user input and advances the revision; inference runs only after begin succeeds; finalization transactionally writes outcome/evidence and advances the revision; only a successful `Completed` finalization promotes an assistant message to history. Early stream disposal finalizes a non-committed cancelled turn with available partial evidence. A finalization failure leaves the turn active for explicit `RecoverAsync`; it is never reported as committed.
- Persistent reset is coordinated with the active turn: it cancels and waits for the turn cleanup, then atomically clears turns and transitions the conversation to idle. Reset/delete reject active turns at the storage boundary. Restored instances carry a revision and stale submissions are rejected as conflicts; persistent configuration is loaded from storage and cannot be silently overridden.
- Conversation and store disposal reject new operations, signal cancellation before disposing owned resources, and defer semaphore/CTS disposal until active operations drain. In-memory conversations retain the same S4 behavior and do not acquire storage resources.
- S5.2 consistency: each persistent `ChatConversation` carries an in-process turn-owner identity. A restored instance sharing the same store cannot recover or finalize another instance's live turn; only the owner can finalize/recover it, while initialization after owner release remains the abandonment boundary. Store mutation operations are serialized so active-turn checks and begin/finalize/reset/delete mutations are atomic within the exclusive store owner.
- The authoritative finalization boundary is the successful store commit. Once finalization commits, its result is not downgraded by a later cancel/reset; reset waits for that turn to become idle and then performs a separate committed reset, leaving both memory and database empty. If abandonment finalization and recovery both fail, the conversation enters `PersistenceFaulted`, exposes `PersistenceError`, preserves the database evidence, and requires explicit `RecoverAsync` before new submission.
- Privacy boundary: local-only storage; SQLite is not encrypted at rest by this slice. Diagnostics remain content-free, and database files (`*.db`, WAL/SHM, SQLite variants) are gitignored. No automatic synchronization, replay, or remote transfer.

## S6 configurable AI profiles

- `LocalAI.Core.Profiles` defines provider-independent `AiProfile`, create/update requests, `IAiProfileStore`, `AiProfileResolver`, and versioned `AiProfileJson`. A profile has a stable ID, name/description, system instruction, optional model, nullable inference options (temperature, context window, maximum output tokens, keep-alive), UTC timestamps, revision, and default designation.
- Resolution precedence is exact: explicit `ProfileResolutionOverrides` values win field-by-field, then the selected profile, then explicit host-supplied `ProfileResolutionDefaults`. Persistent profile construction requires host defaults and stores the fully resolved snapshot; it never re-resolves against later provider defaults. In-memory and non-profile construction remain compatible.
- `SqliteConversationStore` implements profile CRUD, duplication, default selection, revision-checked updates/deletes, and version-1 JSON import/export. Import validates IDs, timestamps, revisions, null options and configuration before mutation; it rejects overwrite and default changes unless explicitly opted in, supports import-as-copy, and returns records re-read from SQLite. Default designation updates timestamps transactionally.
- The S6 migration adds `AiProfiles` and nullable conversation profile provenance (`ProfileId`, `ProfileRevision`) without changing existing turns or deleting data. A profile-created conversation stores the resolved model, system instruction, options, profile ID, and profile revision as a snapshot. Later profile edits/deletion do not alter or silently re-resolve an existing conversation; restore uses the stored snapshot. Existing non-profile `ChatConversation` construction remains unchanged.
- `ChatConversation.FromProfile` provides the in-memory path; `CreateFromProfileAsync` provides the persistent path. Profiles are configuration only: no agent orchestration, tools, permissions, RAG, learning, scheduling, or remote synchronization is introduced.

## S7 reusable WPF chat

- `LocalAI.Chat.Wpf` depends only on Core contracts. `ChatViewModel` owns presentation state and commands; `ChatControl` is a reusable UserControl with no Ollama HTTP, EF Core, static provider, or static conversation state.
- Hosts own `IStreamingChatProvider`, `IConversationStore`, `IAiProfileStore`, and their disposal. The standalone and sample hosts supply the existing Ollama/SQLite implementations and complete provider-neutral defaults, including an explicit 2048-token output default.
- The UI consumes `ChatConversation.StreamAsync`; content deltas are appended incrementally, reasoning deltas remain separate and are not inserted into assistant history, and terminal results distinguish completed, failed, cancelled, and persistence-faulted outcomes. A successful assistant display is only published for a successful Core terminal result.
- Persistent profile conversations are immutable configuration snapshots. Profile selection applies when creating a new conversation; restore uses stored conversation configuration. Disposal cancels only admitted work through Core lifecycle rules and then disposes host-owned resources.
- S7.1 host lifecycle admission is explicit: profile selection creates a replacement conversation before publishing the selection; active generation blocks selection and overlapping sends. Closing prevents new commands, cancels and awaits admitted generation, then disposes the conversation and host-owned store/provider through the deferred-safe path. Cancellation and truncation retain partial evidence but are never presented as successful completion. Provider reachability/model availability and usage/timing are presentation diagnostics only.
- S7.2 extends that admission to initialization, recovery, reset, and shutdown. A single idempotent shutdown task cancels and awaits admitted work before disposing resources. Restored profile ID/revision is presentation provenance, while the persisted conversation snapshot remains authoritative even if the profile is edited or deleted; readiness checks the conversation's selected model. Failed and cancelled responses remain incomplete, and persistence faults disable send until explicit recovery.
- S8 keeps application management in `LocalAI.Standalone`: it owns the SQLite/Ollama composition, a serialized management-operation gate, conversation navigation, profile editing/import/export, and JSON-backed local settings. `ChatControl` remains host-independent and is replaced/restored by the host without transferring history. Provider changes are validated and persisted locally, with restart required before rebuilding host-owned provider composition; no HTTP or EF Core logic is placed in UI controls.
# S8.1 standalone integrity

## S8.4 standalone readiness

`OperationCoordinator` is the authoritative nonqueued admission owner for each composed host/chat environment. Standalone `MainWindow` injects the same coordinator into `StandaloneViewModel` and `ChatViewModel`; replacement leases remain active through preparation, host publication, previous-chat cleanup, and unpublished-replacement disposal. Publication checks shutdown admission, and borrowed leases validate coordinator identity, active ownership, and release state. Coordinator notifications are marshalled to each ViewModel UI context and unsubscribed during disposal. SampleHost owns an independent coordinator.

Standalone remains authoritative for conversation identity: embedded chat new/profile actions call host navigation callbacks, which publish active chat, sidebar selection, and displayed history together. Collection refresh suppresses selection callbacks; failed navigation restores prior selection, and deletion clears the deleted active chat before attempting replacement. Profile snapshots remain immutable and settings use existing provider/Core validation plus atomic replacement.

Standalone host management serializes initialization, navigation, profile/settings mutations, and shutdown through one admission gate. A new conversation is created through Core profile resolution with host defaults before it is exposed; saved model, instruction, and inference options are immutable conversation data. Navigation publishes the sidebar selection only after replacement creation succeeds, and mutation handlers capture the target ID before awaiting storage. Profile catalog refresh is presentation-only and never edits a conversation snapshot. Settings are validated before persistence and replaced atomically. Host shutdown reuses one completion task and awaits chat, management, store, and provider disposal exactly once.

## S9 host context injection

`LocalAI.Core.Context` defines provider-neutral `HostContextItem`, `HostContextScope`, `ContextBudget`, and immutable `HostContextSnapshot` contracts. Hosts supply stable identity, source/provenance, text, scope, and deterministic order; Core rejects duplicate IDs, blank boundaries, invalid scopes, and budget overflow. The budget is a documented character bound, not an exact token-count claim.

Conversation context is explicitly assigned, replaced, removed, or cleared. Request-scoped context is supplied only to one `SendAsync`/`StreamAsync` request. Core captures an immutable combined snapshot before provider execution, so in-flight requests cannot observe later host mutation. Context is rendered as bounded untrusted reference data in a user-role message after resolved system/profile instruction and completed inference history, before current user input; it never becomes a system instruction.

Injected context is not appended to user history, turn evidence, or persistent storage, and is not replayed after restoration unless the host explicitly assigns it again. Context is isolated per conversation; there is no global mutable context, filesystem lookup, database retrieval, RAG, or implicit host data access. `ChatViewModel.ReplaceContextAsync` and `RemoveContextAsync` use the existing operation-coordination boundary. SampleHost demonstrates synthetic `HOST_ALPHA`/`HOST_BETA` replacement only.

S9.1 clarifies lifetime semantics: the injected payload is transient, but a completed assistant response may contain facts derived from it and is ordinary conversation history. Such a response is persisted and replayed like any other completed assistant message; removing the context does not erase information already present in that response. Hosts must use separate conversations when project/context isolation is required.

The rendered budget covers the complete framing, trust notice, deterministic JSON fields, source labels, separators, escaping, and content for the combined conversation/request snapshot. Overflow is rejected before `BeginTurnAsync` or provider execution. JSON escaping plus reserved-marker escaping prevents payload text from changing the structural delimiters. `ChatViewModel.SendAsync(IReadOnlyList<HostContextItem>?, CancellationToken)` forwards explicit request-scoped context under the existing shared operation lease; the parameterless UI command remains unchanged.

## S10 headless AI execution

`LocalAI.Core.Headless.HeadlessAiService` is a provider-independent, stateless execution facade. It accepts an immutable `HeadlessAiRequest`, resolves an optional `AiProfile` with the existing override/profile/default precedence, composes system instruction, authorized structured host context, and the single input message, then calls the borrowed `IChatProvider` or `IStreamingChatProvider`. It never creates or disposes providers, persists requests, reuses history, retries, or shares mutable context.

The public result reports `HeadlessExecutionOutcome`, response content, separate reasoning, model, completion status, usage, timing, and `AiProviderErrorCategory`/message for typed failures. Streaming emits deltas and one terminal `HeadlessAiCompleted` result. Cancellation and provider deadlines retain their existing classifications. Empty context has zero rendered cost; non-empty context uses the S9 structured rendering and character budget.

Example:

```csharp
using var provider = new OllamaChatProvider(new OllamaOptions());
var service = new HeadlessAiService(provider); // service borrows provider ownership
var result = await service.ExecuteAsync(new HeadlessAiRequest
{
    Input = "Respond with exactly: HEADLESS_OK",
    Defaults = new ProfileResolutionDefaults
    {
        Model = "qwen2.5:7b",
        Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 128 }
    },
    Context = [new HostContextItem
    {
        Id = Guid.NewGuid(), Source = "synthetic", Content = "HOST_ALPHA",
        Scope = HostContextScope.Request
    }]
}, cancellationToken);
```

For streaming, consume `ExecuteStreamingAsync` and handle `HeadlessAiDelta` content/reasoning separately before processing the terminal `HeadlessAiCompleted`. The service has no persistence boundary; hosts decide whether outputs are retained, and transient injected context is not automatically stored.

S10.1 captures the request synchronously in the public streaming wrapper, before the returned iterator is enumerated. The private iterator owns only the borrowed provider enumerator. A `finally` disposes that enumerator on natural completion, early consumer disposal, cancellation, provider failure, malformed termination, and consumer disposal after terminal publication; the provider itself is never disposed. Terminal publication occurs only after enumerator cleanup. Cleanup failure replaces a would-be success with a typed failure while retaining accumulated content/reasoning. A consumed stream emits exactly one terminal result; an abandoned stream cannot fabricate a terminal result after its consumer has stopped.

## S11 structured headless execution

`HeadlessAiService.ExecuteStructuredAsync` validates the supplied schema before provider admission, reuses the normal profile/context request snapshot, and calls optional provider-neutral `IStructuredChatProvider` implementations. It never persists, retries, repairs, extracts JSON from prose, creates providers, or disposes borrowed providers. Providers without the capability return `UnsupportedProvider` explicitly.

The supported local dialect is a bounded subset of JSON Schema 2020-12: primitive/object/array types, primitive unions, properties, required, boolean `additionalProperties`, items, enum, const, and basic string/array size constraints. `$ref`, external retrieval, unsupported keywords, malformed schemas, schemas over 64 KiB, and responses over 1 MiB are rejected. Complete response text is preserved; JSON and schema validation run only after a Completed inference outcome, and typed deserialization is available only after validation succeeds. Schema validity does not establish factual or semantic correctness.

Ollama maps the immutable schema element to its native `/api/chat` `format` property. Ordinary text requests retain their existing payload shape.

### S11.1 validation boundary

The supported schema matrix is intentionally restricted to: exact `$schema` URI `https://json-schema.org/draft/2020-12/schema`; `type` (the seven primitive/object/array names and unique unions); `properties`; `required`; boolean `additionalProperties`; `items`; `enum`; `const`; `minLength`/`maxLength`; `minItems`/`maxItems`; and `minimum`/`maximum`. Every keyword is preflighted recursively, including value types, unique arrays, nonnegative integer limits, ordered bounds, duplicate property names, and unsupported keywords. `$ref`, pattern/format/oneOf/allOf/not, external retrieval, and other 2020-12 features are rejected. This is not full JSON Schema 2020-12 compliance.

Numeric values use a bounded exact decimal contract: at most 29 significant digits, scale 0 through 28, and a bounded exponent lexeme of at most 4096 characters/value. Exponent notation is normalized without floating-point conversion; equivalent forms such as `1`, `1.0`, and `1e0` compare equally. Values requiring rounding, underflow, overflow, or unbounded exponent expansion are rejected rather than approximated. Numeric enum/const comparison is semantic, object property order is ignored, array order is significant, and integer accepts only exactly integral values under this contract. String length counts Unicode scalar values. Configured schema/response limits must be positive and within the documented defaults (64 KiB/1 MiB). Validation also bounds depth to 64 and diagnostics to 128. A response received with inference status `Completed` but exceeding the post-receipt response limit remains `InferenceOutcome=Completed` and reports `ValidationOutcome=ResourceLimit`; provider transport limits remain provider-owned and distinct. Duplicate response properties and unsupported numeric values anywhere in the response tree are rejected. Raw response, usage, timing, and inference status remain available independently of validation success.

Headless stream cleanup preserves both primary and cleanup failures, classifies caller cancellation separately from malformed EOF, exposes abandoned cleanup failure through the service-level `LastStreamCleanupFailure` diagnostic property, and never disposes a borrowed provider. That property is not request-correlated result evidence; request-correlated cleanup diagnostics remain deferred hardening.
## S8.5 cancellation and inference context

`ChatConversation` maintains separate display/evidence history and model inference history. User input is retained for audit and cancelled, failed, or incomplete turns retain available partial assistant evidence; only the system instruction and turns with a committed assistant outcome (`Completed`, plus legacy records without an outcome) enter subsequent inference requests. Cancelled exchanges are not replayed after a new send or persistent restoration. No historical records are deleted.

Generation cancellation owns a per-send CTS and generation identity before the UI publishes `Generating`. The shared operation lease remains held through provider stream enumeration/disposal and persistence finalization. Core checks cancellation before publishing each delta, and the ViewModel ignores stale-generation deltas. Send remains unavailable until cleanup and finalization finish. This is client/transport cancellation; server-side Ollama cancellation is not claimed.

The reusable `ChatControl` presents `ChatMessageItem` role and turn metadata directly. Speaker labels, user/assistant/reasoning alignment, backgrounds, response model, profile identity, and nullable timestamps are presentation properties; missing historical metadata remains absent. Persistent `CreatedAtUtc`, `CompletedAtUtc`, and `Model` values are mapped from `ConversationTurnRecord`, while incomplete status and reasoning remain separate. Standalone and SampleHost inherit this behavior through their composed ChatControl instances.

## S8.6 message actions and evidence consistency

`ChatControl` renders one fixed-size message-action button in each message header. Its native WPF `ContextMenu` exposes `Copy message`; the action copies complete role-bound message content without changing existing read-only body selection or Ctrl+C behavior. The action is independent of message wrapping, and restored messages use the same metadata-driven presentation.

`ChatViewModel` validates generation identity and cancellation inside dispatched fragment publication, so queued UI callbacks cannot append content or reasoning after cancellation or replacement. `ChatConversation` replaces turn evidence by turn identity on successful finalization and rebuilds it from persistence on construction, reset, and recovery; no historical metadata is fabricated.

Standalone deletion distinguishes pre-commit failure from committed deletion: before commit the existing active chat remains usable, while after commit the deleted identity is cleared even if replacement creation fails. Rejected navigation restores the selection associated with the actual active conversation ID. Replacement/publication remains under the existing host operation coordination boundary.

## S8.6.1 management commit boundary

`StandaloneViewModel.DeleteAndReplaceAsync` owns deletion, refresh, replacement preparation, host publication, and cleanup under one `OperationCoordinator.OperationLease`. It accepts the same host publication callback used by navigation/new-conversation paths, so publication cannot occur after the lease is released or admission closes. A replacement that cannot be published is disposed before the operation reports failure.

The method records the successful store deletion directly. Failures before that point retain the previous chat; failures after it are represented by `DeletionCommittedException`, allowing `MainWindow` to clear selection and dispose the affected chat without using collection membership as commit evidence. Rejected selection changes restore the active conversation ID with selection callbacks suppressed.

The message action is a fixed-size transparent WPF `Button` in a `Grid` overlay, aligned to the bubble's upper-right header. Its minimal template supplies only the three-dot glyph and subtle hover/focus background; header clearance is reserved without narrowing the wrapped message body. The existing native context menu and read-only selection behavior are unchanged.

## S16 controlled tool execution

`ToolHandlerRegistry` is a host-owned, instance-scoped binding table. A binding is tied to the exact `ToolRegistry` registration identity and is not included in discovery metadata. `ToolExecutionCoordinator` admits one operation at a time, rechecks current registration, handler binding, policy, trusted scope, classification, and invocation fingerprint, and never calls a handler while holding its coordination lock.

Modification execution consumes a current, approved `ToolApprovalRequestSnapshot` atomically before invoking the handler. Consumption is single-use and never restored. Destructive and system-execution classifications remain denied. Replay keys are retained in a bounded fail-closed set, and active ownership remains held through cancellation, deadlines, handler failure, and noncooperative completion.

Execution results distinguish admission rejection, handler invocation, handler-reported failure/cancellation, timeout, cancellation, malformed handler results, and output-schema validation failure. Output validation reuses the restricted structured-schema validator; successful handler execution does not imply valid output. Providers, UI, storage, model discovery, and tool execution authorization remain outside Core's provider-neutral contracts.

## S16.1 authoritative admission

`ToolAuthorizationAuthority` is the trusted host owner of the current immutable permission-policy and scope snapshot. A `ToolExecutionRequest` carries caller context for correlation, but `ToolExecutionCoordinator` obtains current authorization from the authority and rejects stale policy/scope snapshots. `ToolExecutionAuthority` supplies the shared replay boundary when multiple coordinators belong to one host: invocation GUIDs are unique across registrations, execution identities are independently unique, capacity is bounded, and no replay entry is evicted or reset.

Admission is linearized before handler invocation. Registration and handler binding are checked, current authorization is reevaluated, approval is consumed once for modification, and replay is reserved before `_active` is published. Handler code is never run under admission or approval locks. The coordinator's lock order is coordinator admission, then authority replay state, then approval state; no callback is invoked under these locks. Once admitted, later policy replacement cannot revoke the already-admitted operation.

Timeout observation uses an atomic flag and has precedence over a cancellation observed after the deadline. Final status and typed error are published together; handler completion/status evidence is retained, while raw output is exposed only when the final result is a correlated successful schema-valid result. Public diagnostics are bounded/sanitized and do not expose raw handler exceptions or mismatched payloads. Hosts own handler lifetime and must provide cancellation-aware handlers.

## S16.2 trust-boundary enforcement

The S16.2 admission transaction is guarded by one `ToolAdmissionGate` owned by `ToolExecutionAuthority` and attached to the current `ToolAuthorizationAuthority`, `ToolRegistry`, `ToolHandlerRegistry`, and `ToolApprovalCoordinator`. Its lock order is coordinator operation gate, then shared admission gate, then component state locks. Registry/handler/authorization/approval mutations use the shared gate, so they cannot interleave with the committed admission decision. The authority's `TryAdmit` method is the linearization point; replay identities are inserted only after capacity, current authorization, handler binding, and approval consumption succeed.

The coordinator has no compatibility path without an authority. A handler binding is immutable for one registration identity; stale removal is allowed, but replacement requires the registry to issue a new identity. Replay reservations survive all terminal outcomes and are shared by every coordinator attached to the authority. Handler execution and callbacks occur after all admission locks are released.

## S16.3 handler identity integrity

`ToolHandlerRegistry` separates active callable bindings from retained identity metadata. The first binding of a registration identity permanently reserves that identity in a bounded tombstone set; `Remove` clears the active handler but not the reservation. A later `Bind` for the same identity therefore fails, while a newly registered identity can bind normally. The authority also retains ownership of binding identities across handler registries, preventing a second registry attached to the same execution authority from inheriting an old registration's authorization.

Authority composition is an atomic in-process transaction. A process-wide composition barrier serializes component ownership preflight and attachment; within it, the shared admission gate is acquired before component state locks. Current gate ownership, authorization/registry/approval attachment, handler authority ownership, binding identity conflicts, and bounded metadata capacity are checked before any attachment is published. Registry, handler-binding, authorization, and public approval mutations use the same composition-barrier-to-admission-gate ordering during the local-to-shared transition. Execution admission already owns the shared gate, so its internal approval consumption takes only the shared gate and approval state locks; it never acquires the composition barrier beneath the gate. A failed composition therefore leaves candidate ownership unchanged. No handler code runs under these locks, and this is not distributed locking or handler sandboxing.

## S16.4 execution finalization and cancellation integrity

Approval consumption has two explicit boundaries. Public `TryConsume` enters `CompositionSyncRoot`, then the attached shared admission gate, then approval state. `TryConsumeForAdmission` is internal and may be called only by admission while it owns the correct shared gate; it takes only approval state beneath that gate. This preserves the composition-to-gate ordering without acquiring the composition barrier from execution admission.

After successful admission, `ToolExecutionCoordinator` owns the operation through timeout and linked cancellation-source initialization, the pre-invocation checks, handler invocation and actual completion, output validation, result construction, and resource cleanup. One `finally` boundary releases the coordinator slot after cleanup. A noncooperative handler therefore remains the active owner until it returns; no hidden queue, retry, or approval restoration is used.

Finalization uses one precedence rule: an observed deadline overrides caller cancellation; caller cancellation overrides handler/result classification; handler/result classification precedes output-schema validation. The same rule is applied before invocation, after handler completion or fault, after output validation, and before result publication. An unrelated `OperationCanceledException` is classified as handler failure. Handler completion and sanitized reported status remain evidence when timeout, cancellation, or validation changes the final outcome; raw handler output is not exposed unless the final result is correlated, successful, and schema-valid. These statuses describe the request outcome only and make no claim that handler side effects were undone. Core does not own or dispose handlers.

## S16.4.1 final outcome consistency

Admitted execution collects initialization, handler, validation, and cleanup evidence before one `ClassifyFinalOutcome` call. Its precedence is: deadline exceeded; caller cancellation; initialization or execution failure; invalid handler result; output-schema violation; successful execution. Explicit handler-reported failed or cancelled statuses remain the result when no higher-precedence condition applies. Status and typed error are produced together by this classifier.

`ToolExecutionCoordinator` accepts an optional `TimeProvider`. The deadline start is captured immediately after admission; monotonic `GetElapsedTime` determines whether the deadline was breached. A provider timer only cancels the handler cooperatively and is not authoritative for classification. The deadline is observed before invocation, after handler completion/fault, after validation, and before publication. `ToolHandlerCompletionStatus` distinguishes not invoked, normal return, fault, and cancellation exception. Cleanup is attempted independently for each owned in-memory resource; a bounded `CleanupError` is retained without replacing the primary evidence or claiming side effects were reversed.

## S16.5 execution evidence and acceptance boundary

Execution creates one timeout cancellation source and one timer from the injected `TimeProvider`; no independent real-time CTS deadline is used. Timer callback failures are contained, and monotonic elapsed time is the sole final deadline authority. The admitted coordinator slot remains owned through handler completion/fault, output validation, cleanup, final classification, and terminal result construction, with release in the outermost `finally`. A noncooperative handler therefore remains the active owner until it actually completes.

`ToolExecutionResult` is an immutable operational evidence boundary. It preserves execution/invocation identity, admission outcome, handler completion state, sanitized handler-reported status, output-validation outcome, final status/error, cleanup outcome, elapsed time, and `SideEffectsMayHaveOccurred`. `HandlerResult` is populated only for a correlated successful result that passed declared output validation. Raw mismatched output, raw exception details, untrusted handler messages, and sensitive diagnostics are not returned. Error and validation diagnostics are bounded to 64 entries, 4096 characters per entry, and 32768 aggregate characters. Approval history remains distinct from current eligibility: expired approvals cannot be revived by a backward clock, active approvals are protected during retention, and consumed replay identities are never restored. This slice adds no persistent audit storage and does not claim side-effect reversal.

`ToolExecutionResult.AuditEvidence` exposes the immutable audit-safe `ToolExecutionEvidence` projection for both admitted and rejected attempts. It carries the execution ID, invocation ID, and registration identity (registry ID, registration ID, and tool ID). The remaining fields are admission reason, whether the handler was invoked, completion and correlated reported status, output-validation applicability and validity, final status, typed primary and cleanup error kinds, elapsed duration, and side-effect uncertainty. A validation result represents a schema pass only when validation was applicable. Side-effect uncertainty is conservative once a handler has been invoked. The projection excludes invocation arguments and fingerprints, operational output, authorization context, raw exceptions, and diagnostic text. Correlated, schema-valid successful output remains available through the operational result.

The coordinator asynchronously disposes its single deadline timer and drains any cancellation signal already in progress before disposing the linked and deadline sources. It closes the signal to further callbacks even if the timer reports a disposal failure. The drain holds no callback lock across an await. A handler can complete inline on the cancellation callback stack while cleanup yields to let that callback finish. Callback exceptions are contained and recorded as a typed cleanup error, subject to the first cleanup failure taking precedence. Monotonic deadline classification still determines the timeout outcome. Execution ownership is released after terminal result and evidence construction.

## S17 persistent tool execution audit

Core defines the record, query, page, and typed write outcomes. `SqliteConversationStore` implements `IToolExecutionAuditStore` using its existing database, lifetime, exclusive sidecar lock, and mutation gate. S17.1 moves the store selection from the individual execution call to the trusted authority configuration described below.

The allowlist is the S16 evidence plus approval request ID, audit record ID, attempt ID, event kind, and UTC timestamp. The attempt ID joins the admitted and terminal events. Approval request ID is submitted correlation metadata and is only evidence of a consumed approval when paired with successful modification admission. SQLite uses explicit columns for the identities, kind, admission reason, handler report and completion, validation flags, final status, typed errors, elapsed ticks, and side-effect uncertainty. `Sequence` is the database cursor. Arguments and fingerprints, output, scope and policy, previews, prompts, secrets, exceptions, and diagnostic text have no audit columns. The writer never serializes operational request or result objects. Audit remains local and shares the existing unencrypted-at-rest database boundary.

### Admission and terminal transactions

1. Core completes its existing authorization, approval consumption, and replay reservation in memory, then releases the admission locks. The coordinator retains its operation slot. On the audited path it attempts a durable `Admitted` append before calling the handler. A modification requires confirmed persistence. On failure, Core returns `RequiredAuditUnavailable`, keeps the consumed approval and replay reservations, and attempts to audit the rejection. Read, analysis, and proposal execution can proceed with a failed admission write and report that failure separately.
2. Core runs the admitted handler with the existing single monotonic deadline. The handler deadline starts after the admission append returns. After result construction and resource cleanup, Core appends a `Completed` event with actual terminal evidence, then releases execution ownership. Pre-admission rejections and pre-admission cancellation append only a terminal event. Audit writes are independent of caller cancellation. SQLite commits each append independently, and no database transaction spans handler execution or encloses handler side effects.
3. A terminal write failure leaves the actual execution outcome intact. The host can retry the identical record append without rerunning the handler. Rejected attempts can share an execution ID with an earlier attempt while retaining distinct audit identities.
4. On initialization under exclusive ownership, the store appends one `Interrupted` event to each admitted attempt missing terminal evidence. It retains the original admission and records side-effect uncertainty. An interrupted attempt has no inferred handler completion, elapsed duration, or final execution status. Recovery never replays handlers or replaces a terminal record. A crash or a failed write can leave missing terminal evidence even when the handler completed. Side effects and the journal cannot be committed atomically, and approvals and replay authority remain process-local across restarts. Audit history is not an authorization or persistent replay ledger.

The additive `20261212170000_AddToolExecutionAudit` migration creates `ToolAuditEvents` and its indexes without changing conversation, turn, or profile data. A unique record ID and filtered unique terminal index enforce append identity. The store provides no automatic retention or deletion. Local database permissions are the integrity boundary. Query pages contain up to 200 events, ordered by increasing append sequence. The exclusive cursor remains stable with equal timestamps and concurrent appends. Filters cover execution ID, tool ID or exact registration, final status, event kind, and an inclusive-start, exclusive-end UTC timestamp range. Pages reflect committed events at each query, including new appends after the cursor. Hosts can query `Interrupted` by kind because those events have no final execution status.

## S17.1 audit enforcement and integrity

### Trusted audit configuration

Every `ToolExecutionAuthority` requires an explicit immutable `ToolExecutionAuditPolicy`. The host supplies a borrowed `IToolExecutionAuditStore` or explicitly selects `ToolExecutionAuditPolicy.Unaudited`, as the synthetic execution tests do. All coordinators sharing the authority use its store, clock, and write deadline. Neither `ExecuteAsync` nor `ExecuteAuditedAsync` takes a per-call store or audit policy. Both enforce the same audit policy, and `ExecuteAuditedAsync` requires an audit-enabled authority. Hosts keep the borrowed store alive until their audited operations drain.

### Write lifecycle

Each admission and terminal append has its own cooperative deadline on the authority's monotonic clock. The default is five seconds and the maximum is one minute per append. Caller cancellation is independent of these deadlines. An audited modification requires durable admission confirmation before the deadline. A store failure or timeout blocks invocation and retains the consumed approval and replay reservations. Read, analysis, and proposal execution can continue after an admission write failure and report it separately. The handler deadline starts after the admission write settles.

The deadline signals the store token. Completion at or after the deadline is reported as `TimedOut` even if the store reports a commit. The coordinator awaits the actual append task and drains its timer callback before releasing the admitted operation or writing the same attempt's terminal event. A noncooperative store can keep the operation open beyond the deadline. The store implementation must keep its append task active until its write has settled. Independent attempts have their own audit identities and SQLite serializes their mutations. No audit failure changes an observed handler outcome or retries the handler.

### Record invariants and reconciliation

`Admitted` and `Interrupted` carry uncertainty without a terminal outcome. A `Completed` event has terminal evidence. Admission rejection and pre-admission cancellation have no handler or cleanup evidence. Invoked handlers have completion evidence and carry side-effect uncertainty. A handler-reported status and applicable output validation require a returned handler. Final status must agree with validation and the typed primary error. Cancellation and deadline precedence can preserve a handler report that differs from the final status. An admitted execution can finish without invoking a handler, and successful execution can carry a cleanup error. Append order is validated separately from the event's field consistency. Corrupt or contradictory stored evidence is rejected on materialization without rewriting historical rows.

`ToolExecutionResult.AuditPersistence` carries independent admission and terminal write statuses and the exact sanitized records when constructed. An exception or timeout can leave a committed event without an acknowledgment. Retry only the identical record. SQLite confirms an exact existing record even if the terminal event has since been appended, and rejects conflicting evidence. If both events are absent and recovery has not appended a terminal event, retry admission first, then terminal. A missing admission cannot be inserted after a terminal event. Restart recovery can close an attempt as interrupted before reconciliation, which prevents a later completion from replacing that history. An exact-record retry neither authorizes execution nor restores process-local approval or replay state.

## S18.1 local attachments

`LocalAI.Core.Attachments` exposes an immutable snapshot with an attachment ID, path-free original metadata, media type, extraction status, diagnostics, extracted text, and next-request selection. `AttachmentSession` owns the in-memory lifecycle and accepts a stream opener for a selected file. Each extraction owns and closes that stream. Core and WPF add no package dependencies. Plain text and structural parsing use the .NET encoders, JSON and XML readers, and ZIP support.

TXT and Markdown retain text and line structure. CSV validates comma-delimited quoting and retains rows, cells, and quoted line breaks. JSON and XML retain their structured text after validation. These formats support UTF-8 and BOM-marked UTF-16. DOCX reads the main Word document part, with paragraph breaks and tab-separated table cells, including placeholders for horizontal spans. It skips external resources and extracts the document body only. DTDs are prohibited, and relationships, linked objects, field instructions, macros, and scripts are inert. Some document features such as headers, footnotes, images, and precise page layout are outside the extractor.

Defaults are eight attachment slots, 4 MiB per file, 16 MiB aggregate retained originals, 200,000 extracted UTF-16 characters per file, ten seconds per extraction, 2,000 characters per excerpt, and 6,000 rendered characters of attachment references per request. Count, byte, text, duration, excerpt, context, archive expansion, and document depth limits are configurable within bounded ranges. ZIP parsing also caps the central directory at 256 KiB, the entry count at 256, and each opened Word part at 4 MiB. The default total advertised expansion limit is 16 MiB and the default nesting depth is 48. The reader bounds actual input and inflated bytes and does not unpack ZIP entries to disk. Rejected files retain a diagnostic row until removed. Duration is cooperative, so a stream that ignores cancellation can retain its operation until it returns.

The reusable WPF chat uses local file selection, a compact status list, removal, and opt-in next-request inclusion. Attachment changes and extraction use the same host operation admission as sending and navigation. A conversation replacement or disposal drops its attachment session. A valid send consumes the selection and uses request-scoped `HostContextItem` records with plain file-name attribution. Large inputs contribute a labeled prefix excerpt, preferably ending at a line boundary. The attachment budget and the existing combined `HostContextSnapshot` budget apply to serialized reference text. Budget overflow preserves the draft and selection and prevents provider invocation. The context wrapper renders attachment content as untrusted user-role reference data.

The WPF opener uses read-only streams for explicitly chosen regular files on local drives. It checks path components for reparse points and offline attributes and rejects network and device paths. It does not scan directories. Import retains neither original bytes nor absolute paths after extraction, and the toolkit adds no attachment persistence or background transmission. The picker disables adding files to Windows Recent Items. An explicit send can supply an included excerpt to the existing local provider. Provider responses may contain derived attachment information and may be persisted with conversation history. Removing an attachment does not erase information from those responses.

## S12 independent host composition

`LocalAI.SampleHost` is an application-bound demonstration that consumes only public contracts from Core, Storage, Ollama, and Chat.Wpf. It owns exactly one provider, store, operation coordinator, embedded chat view model, and headless service. Chat and structured review share the provider and coordinator; the host closes admission and drains operations before disposing those resources.

The sample defines two synthetic project identities at the host boundary. Each maps to a separate persistent conversation created from a dedicated inspection profile and receives a separate conversation-scoped context item. Structured review uses the Core `HeadlessAiService` and `IStructuredChatProvider` path with native Ollama schema support. Review output is pending until validated/deserialized and explicit accept; rejection never mutates source observations. No context retrieval, implicit persistence, automatic report generation, or production application dependency is introduced.
# S12.3 host integration boundary

SampleHost composes the existing provider, SQLite store, `OperationCoordinator`, `ChatViewModel`, and `HeadlessAiService`; it does not duplicate AI infrastructure. The host owns stable synthetic project IDs and a dedicated identity index mapping projects to persisted conversation IDs and the inspection profile ID. The identity index is recoverable metadata, not a replacement for database ownership or conversation records.

Project transitions use one borrowed coordinator lease for conversation restoration, transient context assignment, and active-project publication. Host context is untrusted, conversation-scoped, revisioned source data and is refreshed before inference. It is not written as user history. Review proposals retain exact source snapshot/revision and execution identity; acceptance stores derived review data separately, while source edits, cancellation, failed execution, and shutdown invalidate pending publication.
