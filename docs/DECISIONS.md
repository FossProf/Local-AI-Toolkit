# Decisions - LocalAI Toolkit

## D-001 - Solution format: `.sln`
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Use classic `LocalAI.Toolkit.sln`.
- **Rationale:** Universally supported by installed .NET tooling; `.slnx` support varies by SDK/tooling version and is not required. Spec allows `.slnx` only if justified by installed tooling.

## D-002 - .NET 10 SDK pin with local install
- **Date:** 2026-12-07
- **Status:** Accepted (deviation recorded)
- **Decision:** Pin SDK to `10.0.100` with `rollForward: latestFeature` in `global.json`. A local copy of SDK `10.0.100` was installed into `.dotnet/` (gitignored) because only .NET 9 SDKs were installed system-wide while a .NET 10 runtime was present.
- **Rationale:** S0 requires .NET 10 LTS and a pinned compatible SDK. Installing a local SDK is the least-invasive way to meet the requirement without modifying system-wide machine state. The `.dotnet/` folder is gitignored.
- **Impact:** Build/test commands must use `.\.dotnet\dotnet.exe` (or a shell with that SDK on PATH) on this machine unless/until a system-wide .NET 10 SDK is installed.

## D-003 - Centralized build/package management
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Use `Directory.Build.props` for shared properties and `Directory.Packages.props` for centralized package versions.
- **Rationale:** Conventional, reduces drift, meets S0 requirement.

## D-004 - Minimal S0 scaffolding (no speculative abstractions)
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Create only the projects/markers required for S0 (a `ToolkitInfo` marker in Core, an `OllamaProviderInfo` marker in provider, a placeholder `ChatControl`). No interfaces, DI containers, or framework packages.
- **Rationale:** Spec forbids unnecessary frameworks/placeholder abstractions and defers speculative interfaces until their implementation slice.

## D-005 - Architecture boundary tests
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Add reflection-based dependency tests verifying Core has no `LocalAI.*` references and Ollama references Core but not WPF/hosts.
- **Rationale:** Meaningful, low-cost enforcement of stated architecture rules; avoids tautological tests.

## D-006 - Preserve pre-existing repo files
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Preserved existing `README.md` and `.gitattributes` (updated README to meet S0 content). Overwrote `AGENTS.md` to match the required standing instructions.
- **Rationale:** User-instruction to preserve existing user changes; AGENTS.md content was explicitly specified by the task.

## D-007 - Omitted optional ContinuousIntegrationBuild property
- **Date:** 2026-12-07
- **Status:** Accepted (deviation recorded)
- **Decision:** Omitted the optional `ContinuousIntegrationBuild` MSBuild property from `Directory.Build.props`; retained `Deterministic=true`.
- **Rationale:** The property is optional for S0 and was removed after a quoting/escaping issue during file creation. Deterministic builds remain enabled; behavior is conventional for local builds.

## D-008 - Default model/runtime baseline
- **Date:** 2026-12-07
- **Status:** Accepted (baseline; not production-qualified)
- **Decision:** Default development model is `qwen2.5:7b` (configurable). Provider baseline: Ollama `0.40.21`, default endpoint `http://127.0.0.1:11434` (configurable). Defaults: `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1, streaming when implemented.
- **Rationale:** External review measured baseline on target-class hardware (i3-1215U, 16 GB RAM, CPU inference): 5.1 GB model allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue observed. Meets S0 baseline needs but is not production-qualified.
- **Impact:** S2 retains automated benchmarking; further manual model selection deferred.

## D-009 - Local-first, remote-capable policy
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Architecture is local-first and remote-capable by configuration. No required cloud services, no automatic external data transfer, no remote infrastructure, and no commercial provider implementation. Remote endpoint use requires explicit authorization and future security controls.
- **Rationale:** Preserves local/offline default while keeping endpoint configuration flexible without introducing unapproved cloud dependencies or security exposure.

## D-010 - S1 provider abstraction shape
- **Date:** 2026-12-07
- **Status:** Accepted (S1 scope)
- **Decision:** Core defines minimal provider-agnostic contracts (`IChatProvider`, `ChatRequest/Response/Message/Options`, metrics, `AiProviderException`). Ollama provider implements them with `HttpClient` and internal DTO mapping; no Ollama types leak into Core.
- **Rationale:** Meets S1 objective with smallest reusable surface; avoids speculative abstractions (no streaming/persistence/agent interfaces yet).

## D-011 - S1 loopback enforcement and redirect safety
- **Date:** 2026-12-07
- **Status:** Accepted (security control; hardened in S1.1)
- **Decision:** `OllamaChatProvider` validates endpoint as loopback on construction and per request; rejects redirects (no auto-redirect) and disables system proxy. Arbitrary `HttpMessageHandler` injection is restricted to an internal test seam (`InternalsVisibleTo` tests); public production API does not expose handler injection.
- **Rationale:** Enforces loopback-only actual requests until remote authorization/security controls exist and prevents redirect/proxy/handler bypass.

## D-012 - Length-limited completion is not success
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** `ChatCompletionStatus.LengthLimited` maps from Ollama `done_reason=length` and `ChatResponse.IsSuccess` is true only for `Completed`.
- **Rationale:** Preserves distinction between transport success, completed generation, and valid natural completion; prevents truncated output from being reported as successful completion.

## D-013 - S1.1 option precedence
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Request options are explicit overrides. Unspecified values inherit configured provider defaults, then toolkit baseline. `ChatRequestOptions` properties are nullable (no baked-in baseline) so omission is distinguishable.
- **Rationale:** Prevents accidental baseline shadowing of provider-configured defaults.

## D-014 - S1.1 concurrency scope
- **Date:** 2026-12-07
- **Status:** Accepted (S1.1 scope)
- **Decision:** Enforce configurable inference concurrency (default 1) within a provider instance via an async `SemaphoreSlim` gate; cancellation-aware wait; gate released on success/failure/cancellation.
- **Rationale:** Prevents accidental parallel local inference overload. Shared runtime-wide scheduling across instances is deferred.

## D-015 - S1.1 reasoning/content separation
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Preserve optional provider reasoning/thinking content as a separate neutral `ChatResponse.ReasoningContent` field; do not concatenate, strip, or fabricate.
- **Rationale:** Maintains transparency without corrupting primary content.

## D-016 - S1.1 live test accounting
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Opt-in live Ollama tests use `[SkippableFact]` and skip when `LOCALAI_RUN_LIVE_TESTS!=1`; default deterministic runs exclude `Category=Live`.
- **Rationale:** Disabled live tests must not be counted as executed passes.

## D-017 - S2.1 benchmark exit semantics
- **Date:** 2026-12-08
- **Decision:** Benchmark CLI exits 0 when the run executed (including model-quality failures), 1 for infrastructure/execution failure, 2 for invalid configuration, 130 for user cancellation. Reports are persisted before failure exit where practical.
- **Impact:** Automation can distinguish harness/infra failures from model quality outcomes.

## D-018 - S2.1 result classification and denominators
- **Date:** 2026-12-08
- **Decision:** Separate transport, generation, automated validation, manual review, and final task disposition. Timeouts/infra failures/cancellation are unevaluated (not model-quality fails). Unsupported cases are explicit and excluded from quality denominators.
- **Impact:** Prevents misleading pass/fail rates and preserves manual-review limits.

## D-019 - S2.1 residency evidence
- **Date:** 2026-12-08
- **Decision:** Record requested mode separately from observed runtime residency. Warm/cold claims require diagnostics evidence; failed warmups do not establish warm state.
- **Impact:** Cold/warm comparisons remain evidence-based.

## D-020 - S2.1 diagnostics transport boundary
- **Date:** 2026-12-08
- **Decision:** Benchmark diagnostics use the same loopback-only/no-redirect/no-proxy/no-credentials boundary as provider transport; no public arbitrary handler injection.
- **Impact:** Diagnostics cannot bypass S1.1 security constraints.

## D-021 - S2.2 residency observation and aggregate integrity
- **Date:** 2026-12-08
- **Status:** Accepted (externally accepted)
- **Decision:** Observe runtime residency immediately before each measured inference request; do not reuse stale evidence. Cold prep/verify is per measured cold repetition. Warmup success does not establish measured-run residency. Unsupported cases must not trigger probe/cold prep/inference/unload. Performance aggregates separate observed residency states; artifact writes use atomic no-overwrite creation.
- **Rationale:** Prevents misleading cold/warm claims and protects benchmark evidence integrity.

## D-022 - S3 provider hardening contract
- **Date:** 2026-12-08
- **Status:** Accepted (externally accepted)
- **Decision:** Keep `IChatProvider` provider-neutral and extend it with `CheckHealthAsync` + `IDisposable`. Add provider-neutral error category/health/diagnostic contracts. Validate config before use, enforce bounded inference (180s default) and health (10s default) deadlines including queue wait, preserve caller-cancellation precedence, and keep instance-level concurrency (default 1). No automatic retries/fallback/model switching.
- **Rationale:** Establishes production-oriented reliability/lifecycle foundation before S4 streaming without breaking provider independence or S2 benchmark semantics.

## D-023 - S3.1 provider lifecycle and health semantics
- **Date:** 2026-12-08
- **Status:** Accepted (externally accepted)
- **Decision:** Disposal is admission-aware: operations admitted before disposal complete deterministically with `Disposed`, new calls are rejected, and gate/HTTP resources are released only after the last active operation ends (idempotent). Provider-owned disposal is classified as `Disposed` and never leaks raw `ObjectDisposedException`. Health uses one overall deadline and one gate acquisition; version success preserves reachability even if inventory fails/times out; model availability is tri-state (`bool?`); malformed/absent version does not establish runtime identity. Chat diagnostics distinguish `completed`/`length-limited`/`failed`/error and carry typed error/completion enums serialized as strings. Timeouts are not caller cancellations in benchmark results (exit 1 for timeout, 130 only for user cancellation).
- **Rationale:** Addresses external review findings R01-R07 without changing provider-neutral boundaries, S2 benchmark result semantics, or historical evidence.

## D-024 - Persistent-context handoff governance
- **Date:** 2026-12-08
- **Status:** Accepted
- **Decision:** Treat the repository as the persistent source of truth for interchangeable agent sessions. `docs/HANDOFF.md` is the session entry point (latest accepted baseline, current authorized slice/status, objectives, source locations, constraints, open findings, environment/verification, deferred scope, next action). `AGENTS.md` requires reading it at session start, selectively loading slice-relevant docs, refreshing it when a slice completes/changes, preferring fresh sessions between major slices, and never self-authorizing/self-approving work.
- **Rationale:** Prevents stale chat context from being required and keeps acceptance external.
- **Impact:** New sessions resume from repo state; HANDOFF must be updated on slice transitions.

## D-025 - S4 streaming contract
- **Date:** 2026-12-08
- **Status:** Externally accepted (incl. S4.1 corrections)
- **Decision:** Add a separate `IStreamingChatProvider : IChatProvider` rather than modifying `IChatProvider`. Streams are `IAsyncEnumerable<ChatStreamEvent>` of `ChatStreamDelta` (optional content/reasoning) and `ChatStreamCompleted` (model/status/finish/usage/timing). Terminal events are emitted only for provider-reported completion; errors/cancellation/deadline/disposal/premature EOF throw classified `AiProviderException` (EOF = `MalformedResponse`) instead of fabricating completion.
- **Rationale:** Preserves non-streaming compatibility (including S2 benchmark `IChatProvider` consumers) and avoids dishonest terminal states.
- **Impact:** Ollama implements both interfaces; benchmark provider unchanged.

## D-026 - S4 conversation history and metrics semantics
- **Date:** 2026-12-08
- **Status:** Externally accepted (incl. S4.1 corrections)
- **Decision:** Reusable in-memory `ChatConversation` commits the user message at submission start (raw input) and the assistant message only on `Completed` with a matching turn version. Length-limited/failed/cancelled/error turns keep the user message and expose partial output without promoting it to history. `Reset()` clears history (restores system instruction) and cancels the active turn. Overlapping submissions throw `InvalidOperationException`. Client metrics report queue-inclusive elapsed and time-to-first content/reasoning; provider usage/timing are preserved; streaming is fragment-level, not token-level.
- **Rationale:** Keeps history truthful under failure/cancellation/reset and avoids false latency/token claims.
- **Impact:** Persistence (S5) must build on these commit semantics rather than reinterpreting partial turns.

## D-027 - S4 stream lifecycle and disposal semantics
- **Date:** 2026-12-08
- **Status:** Externally accepted (incl. S4.1 corrections)
- **Decision:** Provider streaming validates eagerly but acquires admission, concurrency gate, HTTP response, and deadline only when enumeration begins; resources are held until enumeration completes or is disposed (unenumerated streams acquire nothing). The inference deadline includes queue wait; caller cancellation keeps precedence. Early disposal releases the gate and emits one `early-exit` diagnostic; every stream emits exactly one terminal `chat-stream` diagnostic. `OllamaChatProvider` now disposes its owned disposal `CancellationTokenSource` in `DisposeResources` after the last admitted operation ends (superseding the earlier non-disposal note) while keeping disposal admission-safe/idempotent.
- **Rationale:** Aligns streaming with S3/S3.1 lifecycle guarantees and prevents leaked resources.
- **Impact:** Diagnostic outcome vocabulary adds `early-exit`; disposal behavior is stricter than S3.1.

## D-028 - S4.1 streaming and conversation integrity corrections
- **Date:** 2026-12-09
- **Status:** Externally accepted
- **Decision:** Async iterators use `[EnumeratorCancellation]` so method-token and `GetAsyncEnumerator`/`WithCancellation` tokens combine, with caller cancellation retaining precedence. The conversation disposes the provider enumerator and classifies cleanup failures before finalizing state or publishing the terminal event; cleanup failure downgrades a successful outcome and prevents an assistant commit. Assistant commit is decided once under the conversation lock by checking turn version and cancellation; late `Reset()`/`Cancel()` converts would-be completion to `Cancelled` without committing. Add public `Cancel()` that cancels only the active turn, preserves history, and is safe/idempotent when idle. Provider disposal signals cancellation first and defers disposing the owned CTS/resources until cancellation signaling has completed, while remaining admission-safe/idempotent.
- **Rationale:** Resolves S4 review findings R01-R06 without changing provider-neutral boundaries, non-streaming behavior, or S4 public streaming contracts.
- **Impact:** Terminal publication occurs after provider cleanup and turn finalization, and commit decisions respect turn ownership at the boundary; explicit cancellation is available without clearing history; reasoning live coverage remains deferred (KI-004).

## D-029 - S5 local SQLite persistence boundary
- **Date:** 2026-12-09
- **Status:** Implemented (pending external review)
- **Decision:** Add storage-neutral persistence contracts to `LocalAI.Core` and implement them in `LocalAI.Storage` with EF Core SQLite 10.0.16. Default database path is `%LOCALAPPDATA%\LocalAI Toolkit\conversations.db`, with explicit path override. Use migrations (no destructive reset), persistent conversations and ordered turns, JSON option/metrics fields, cascade delete, sequence uniqueness, and a filtered unique active-turn index. Persist user input before inference; finalize turn evidence transactionally; return `PersistenceFailed` and do not promote assistant content when finalization fails. Recover unfinished turns as `Interrupted`. Persistent reset requires `ResetAsync()`; sync `Cancel()` remains valid. Keep storage local-only and unencrypted at rest in this slice; do not claim secure deletion, encryption, remote sync, or automatic replay.
- **Rationale:** Provides durable local conversation history without leaking storage/provider/UI dependencies into Core, and preserves S4 truthfulness around partial, failed, and cancelled turns.
- **Impact:** `LocalAI.Storage` and `LocalAI.Storage.Tests` added; database/WAL/SHM files remain gitignored; profiles and application-level storage UI remain future slices.

## D-030 - S9 host context injection boundary

- **Date:** 2026-12-10
- **Status:** Implemented (pending external review)
- **Decision:** Keep host context provider/UI/storage independent through immutable Core snapshots. Conversation-scoped items are explicitly replaceable/removable; request-scoped items exist for one request. Compose context as bounded, deterministic, untrusted user-role reference data after system/profile instructions and completed inference history, before current input. Reject invalid/over-budget input rather than silently truncating, and never persist injected context or replay it after restore.
- **Rationale:** Gives hosts explicit scoped context without changing conversation truth, system-instruction authority, or storage schemas.
- **Impact:** Core exposes context contracts and request parameters; WPF exposes coordinated conversation-context mutation; SampleHost has only a synthetic marker demonstration. Token-aware budgeting, retrieval, RAG, injection defense, and production host integrations remain out of scope.

## D-031 - S9.1 context lifetime and rendered budget

- **Date:** 2026-12-10
- **Status:** Implemented (pending external review)
- **Decision:** Treat injected context as transient input, while treating assistant responses as normal conversation data. Responses may preserve facts derived from context and may be persisted/replayed; removing context does not erase those facts. Enforce the character budget over the exact combined structured rendering, including framing and escaping, and reject before persistence or inference.
- **Rationale:** Separates lifecycle of host input from ordinary assistant history and makes budget behavior deterministic without claiming token precision or injection immunity.
- **Impact:** Added structured JSON boundaries, reserved-marker escaping, WPF request-scoped send API, and targeted lifecycle/persistence tests. Project isolation remains a host responsibility through separate conversations.

## D-032 - S10 headless execution boundary

- **Date:** 2026-12-10
- **Status:** Implemented (pending external review)
- **Decision:** Expose stateless headless execution through `LocalAI.Core.Headless.HeadlessAiService`. Requests are immutable snapshots composed from resolved profile/instruction settings, authorized context, and one explicit input. The service calls a borrowed provider, supports non-streaming and streaming results, and reports typed outcomes, reasoning, metrics, and failures without persistence, hidden history, retries, provider construction, or disposal.
- **Rationale:** Provides reusable application-directed execution without coupling Core to WPF, SQLite, Ollama, agents, or structured-output infrastructure.
- **Impact:** Hosts retain provider lifetime and decide output retention/privacy. Structured output, server/CLI hosting, retrieval, and autonomous behavior remain future scope.

## D-033 - S10.1 headless stream lifecycle boundary

- **Date:** 2026-12-11
- **Status:** Implemented (pending external review)
- **Decision:** Capture headless streaming requests in the public wrapper, own only the provider enumerator, and dispose it in a `finally` before publishing one terminal result. Cleanup failures downgrade success and preserve partial evidence; cancellation wins over late deltas. The borrowed provider remains caller-owned.
- **Rationale:** Aligns headless streaming with the established conversation lifecycle without introducing provider ownership or persistence into Core.
- **Impact:** Early-abandoned streams have cleanup guarantees but cannot publish a terminal result to a consumer that has stopped consuming. Structured output and semantic quality validation remain out of scope.

## D-034 - S11 structured output boundary

- **Decision:** Add an optional `IStructuredChatProvider` capability and keep structured execution in `HeadlessAiService`. Core validates a bounded local JSON Schema 2020-12 subset before inference; providers opt into native schema transport.
- **Rationale:** This preserves ordinary text behavior and Core/provider boundaries while making inference completion, schema validity, raw evidence, and semantic quality distinct facts.
- **Impact:** Structured requests are stateless and nonpersistent. No schema references, network retrieval, retries, repair, or arbitrary JSON extraction are allowed. Ollama owns only native serialization.

## D-036 - S12 independent host integration

- **Status:** Implemented (pending external review)
- **Decision:** Keep application-specific synthetic inspection workflow in `LocalAI.SampleHost`. Compose one provider, store, shared coordinator, embedded chat, headless service, profile, and project-scoped context through public APIs; persist separate conversation identities per synthetic project.
- **Rationale:** Demonstrates independent consumption without coupling Core to a production application or duplicating provider infrastructure.
- **Impact:** Review results require completed inference, schema validation, and typed deserialization before presentation as application data. Accept/reject is explicit, source observations remain unchanged until acceptance, and no live S12 evidence is claimed until manually run.

## D-035 - S11.1 restricted validation semantics

- **Status:** Implemented (pending external review)
- **Decision:** Keep structured validation provider-independent and dependency-free using an explicitly bounded JSON Schema 2020-12 subset. Preflight rejects unsupported or malformed schemas before provider admission; semantic JSON comparison uses parsed values, decimal numeric equality, object order independence, and array order preservation.
- **Rationale:** This enforces every advertised keyword without implying unsupported dialect coverage or introducing a broad validation dependency.
- **Impact:** Numeric validation is limited to the .NET decimal range, validation is bounded to depth 64/128 diagnostics, and post-receipt response limits are reported separately from provider completion.
# S12.1 decisions

- SampleHost receives current observations through explicit, untrusted conversation context. Context is refreshed under the same operation lease as project/conversation publication; no implicit retrieval or raw context persistence is added.
- Stable project GUIDs, conversation GUID mappings, and the inspection profile GUID are stored in a host-only identity index beside a dedicated SampleHost database. Display names remain non-authoritative, and malformed index metadata is rebuilt without destructive database reset.
- Review acceptance is a separate derived-data action. A proposal is bound to project, exact source revision/snapshot, and execution identity; source edits, cancellation, failure, or shutdown invalidate it.

# S12.2 decisions

- Treat inference completion, structured validation, typed deserialization, and application proposal publication as separate outcomes. Only a current, non-cancelled, identity-matching result may become a pending proposal.
- Clear prior proposals at review admission and retain the shared operation lease through result publication and cleanup. Cancellation callbacks run outside application state locks; stale results cannot republish after source edits or shutdown.
- Validate identity mappings before association and reject duplicate or malformed conversation GUIDs. The SampleHost database remains dedicated and existing persisted records are never silently reassigned.

# S13 decisions

- **Status:** Implemented (pending external review)
- **Decision:** Keep tool contracts and `ToolRegistry` in `LocalAI.Core.Tools`; a separate `LocalAI.Agents` project is not justified while this slice defines no orchestration or execution. Registries are host-owned, instance-scoped, thread-safe, and use ordinal stable identifiers.
- **Rationale:** Tool metadata and future invocation contracts are provider/UI/storage-independent and can be consumed by multiple hosts without creating a second infrastructure owner.
- **Impact:** Registration validates the existing restricted structured-schema subset and returns immutable metadata snapshots. Risk classification is descriptive only; no registration grants permission, exposes handlers, invokes models, or performs operations. Permission, approval, execution, and audit remain future boundaries.

# S14 decisions

- **Status:** Implemented (pending external review)
- **Decision:** Keep permission evaluation in `LocalAI.Core.Tools` as a deterministic, stateless host-policy evaluation boundary. Policies contain exact registration-and-scope grants plus explicit denials; evaluation requires a current registry-bound invocation and trusted host scope.
- **Rationale:** This separates validation, authorization, approval, and execution while making the default-deny and fail-closed rules testable without provider, UI, model, or tool-handler dependencies.
- **Impact:** ReadOnly/Analysis/Proposal grants produce `Allowed`; Modification produces `ApprovalRequired`; Destructive/SystemExecution and all stale, cross-registry, ungranted, out-of-scope, or explicitly denied requests produce `Denied`. Decisions are point-in-time and do not execute tools. `ToolErrorCode.InvalidRequest` is reserved for future request-construction failures.

# S15 decisions

- **Status:** Implemented (pending external review)
- **Decision:** Keep human approval as an instance-scoped host coordinator over current permission decisions. Approval requests are immutable snapshots tied to exact invocation fingerprint, registration, policy snapshot, and trusted scope; host-only resolution is terminal and single-winner.
- **Rationale:** This preserves separation between validation, permission, approval, and execution while making expiry, invalidation, concurrency, and future admission checks deterministic without a database, UI, model authority, or handler dispatch.
- **Impact:** Only fresh `ApprovalRequired` decisions can create pending requests. Changed invocation, registration, policy, scope, or permission invalidates them. Approval is not execution; single-use consumption and actual execution remain S16 scope.

# S16 decisions

- **Status:** Implemented (pending external review)
- **Decision:** Keep controlled execution in `LocalAI.Core.Tools` with a host-owned `ToolHandlerRegistry` and instance-scoped `ToolExecutionCoordinator`; do not create an agent project or provider-specific dispatcher.
- **Rationale:** Execution must remain explicitly host-admitted while preserving the existing separation between schema validation, permission, human approval, and handler invocation. Exact registration identities and immutable validated invocations provide the boundary needed for stale/cross-host rejection.
- **Impact:** Read-only/analysis/proposal execution requires a current `Allowed` decision; modification requires a current `ApprovalRequired` decision and atomic approval consumption; destructive/system execution is denied. Handlers are invoked outside locks, one operation is active per coordinator, and cancellation/deadline ownership lasts through actual handler completion. Output-schema validation remains distinct from handler success.

# S16.1 decisions

- **Status:** Implemented (pending external review)
- **Decision:** Separate trusted host authorization from request correlation and make replay state a host-owned `ToolExecutionAuthority` shared by composed coordinators.
- **Rationale:** A caller-supplied policy/scope snapshot cannot prove current authorization, and coordinator-local replay state permits bypass through a second coordinator. Shared immutable authority snapshots and bounded identity reservations close both gaps without introducing persistence or a second execution infrastructure.
- **Impact:** Policy/scope replacement rejects stale requests; invocation IDs and execution IDs are single-use across the authority. Approval is consumed before invocation, handler code executes outside locks, and admitted operations are not retroactively revoked by later policy changes. Timeout/cancellation evidence and bounded sanitized diagnostics remain explicit.

# S16.2 decisions

- **Status:** Implemented (pending external review)
- **Decision:** Remove authority-optional execution and attach one shared admission gate to all mutable state participating in admission.
- **Rationale:** Compatibility execution from caller-supplied authorization is an unacceptable trust-boundary bypass. Independent locks allow policy, registration, binding, approval, and replay checks to observe different points in time. A host-owned gate gives the transaction one explicit linearization point without running handler code under the lock.
- **Impact:** Replay capacity is checked before approval consumption; identities are reserved only on successful admission and never released. Handler replacement cannot inherit authorization, stale cleanup remains possible, and every coordinator must be composed with a trusted authority.
