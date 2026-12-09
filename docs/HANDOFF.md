# Handoff - LocalAI Toolkit

Entry point for a fresh agent session. Read this first, then load only the docs relevant to the current slice. This file is a pointer and status snapshot, not a duplicate of architecture/history (see `docs/ARCHITECTURE.md`, `docs/CHANGELOG.md`, `docs/DECISIONS.md`).

## Latest accepted baseline
- S0/S0.1/S1/S1.1/S2/S2.1/S2.2/S3/S3.1: **externally accepted** (S3.1 baseline commit `c3e4af6`, `fix: resolve S3 provider reliability review findings`).
- S4: **conditionally accepted** (commit `d5c0a7f`, `feat: implement reusable streaming chat foundation`); S4.1 review corrections are pending external review.
- S3.1 deterministic tests: 79 passed / 0 failed (Core 7, Ollama 57 `Category!=Live`, Benchmarks 15).
- Baseline runtime: Ollama `0.40.21`, loopback `http://127.0.0.1:11434`, default model `qwen2.5:7b`, `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, instance concurrency 1, inference deadline 180s, health deadline 10s.

## Current authorized slice
- **S4.1 - Streaming and conversation integrity (S4 review corrections R01-R06).**
- **Status:** Implemented; **pending external review** (no self-approval).
- Scope: correct async-iterator cancellation, cleanup/state restoration, terminal ordering, commit-boundary determinism, minimal explicit conversation cancellation, and provider disposal lifecycle. Non-streaming behavior preserved. No UI, persistence, profiles, tools, or agents.

## Immediate objectives
1. External review of S4.1 integration of R01-R06: cancellation tokens, cleanup-before-terminal, reset/cancel commit boundary, public `Cancel()`, and disposal signalling.
2. Keep non-streaming `IChatProvider`/benchmark behavior unchanged (compatibility).
3. Preserve provider/UI independence: no Ollama-specific logic in `LocalAI.Core`.

## Relevant source locations
- Streaming contracts: `src/LocalAI.Core/Abstractions/IStreamingChatProvider.cs`, `src/LocalAI.Core/Models/ChatStreamEvent.cs`.
- Conversation (in-memory, reusable): `src/LocalAI.Core/Conversation/` (`ChatConversation`, `ConversationOptions`, `ConversationStreamUpdate`, `ConversationTurnResult`, `ConversationTurnOutcome`, `ConversationClientMetrics`, `ConversationState`).
- Provider streaming/lifecycle: `src/LocalAI.Providers.Ollama/OllamaChatProvider.cs` (`StreamChatAsync`, `StreamCoreAsync`, `BeginOperation`, `DisposeResources`), `OllamaOptions.cs`.
- Core conversation tests: `tests/LocalAI.Core.Tests/ConversationTests.cs`, `ConversationS41Tests.cs`, `FakeStreamingChatProvider.cs`.
- Ollama streaming tests: `tests/LocalAI.Providers.Ollama.Tests/OllamaChatProviderStreamingTests.cs`, `OllamaChatProviderS41Tests.cs`, `GatedReadStream.cs`, `StubHttpMessageHandler.cs`.
- Benchmark harness (unchanged semantics): `tools/LocalAI.Benchmarks/`, `tests/LocalAI.Benchmarks.Tests/`.

## Architecture constraints
- `LocalAI.Core`: provider- and UI-independent; no provider-specific or application-specific logic.
- `LocalAI.Providers.*`: implement Core abstractions; provider/client specifics stay here.
- `LocalAI.Chat.Wpf`: Core-only dependency; UI concerns only.
- Hosts compose; reusable libraries never reference hosts.
- No paid/cloud dependencies; no secrets/artifacts in Git; loopback-only enforcement and no-redirect/no-proxy controls remain in force.
- Keep changes minimal/conventional; no speculative abstractions or frameworks.

## S4/S4.1 semantics snapshot
- `IStreamingChatProvider : IChatProvider` adds `StreamChatAsync(ChatRequest, CancellationToken)`; `IChatProvider` is unchanged. `[EnumeratorCancellation]` combines method and `GetAsyncEnumerator`/`WithCancellation` tokens for provider and conversation iterators.
- `ChatStreamEvent` = `ChatStreamDelta` (`Content?`, `Reasoning?`) or `ChatStreamCompleted` (model/status/finish/usage/timing). Terminal is emitted only on provider success; error/cancel/EOF throw classified `AiProviderException` (EOF -> `MalformedResponse`).
- Provider stream is lazy: validation is eager; admission/gate/resources acquired only when enumeration begins and held until enumeration completes/disposes. Provider enumerator cleanup happens before the conversation finalizes state or publishes the terminal result; cleanup failures are classified and prevent a successful commit.
- Conversation history: user message committed at submission start; assistant message committed only on `Completed` inside the version/cancellation boundary. `Reset()` clears history (keeps system instruction) and cancels the active turn; public `Cancel()` cancels only the active turn, preserves history, and is idempotent when idle. Late Reset/Cancel invalidates completion as `Cancelled` without committing.
- Length-limited/failed/cancelled/error turns keep the user message and do not promote partial output. Overlapping submissions throw `InvalidOperationException`. Client metrics: total elapsed (queue-inclusive), time-to-first content/reasoning; provider usage/timing preserved; fragment-level streaming.
- Provider disposal cancels owned work, waits for cancellation signalling to finish before disposing the owned CTS/resources, and remains admission-safe/idempotent. Diagnostics: one terminal diagnostic per stream; `chat-stream` outcomes include `completed`/`length-limited`/`failed`/`cancelled`/`timeout`/`disposed`/`error`/`early-exit`.

## Outstanding findings / tech debt
- Streaming reasoning separation is covered by deterministic tests; the installed baseline model (`qwen2.5:7b`) did not emit reasoning during live S4/S4.1 verification (see `docs/KNOWN_ISSUES.md`).
- Server-side Ollama cancellation is not claimed/verified beyond client/transport cancellation.
- Cold unload verification remains best-effort (KI-003).
- Pre-existing analyzer warnings (CA1707 etc.) remain; not introduced by S4/S4.1.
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
- S4.1 verified: Debug/Release builds pass (0 errors; pre-existing warnings); deterministic tests 132 passed / 0 failed (Core 35, Ollama 82 `Category!=Live`, Benchmarks 15); targeted live R06 inspection-summary run recorded in `docs/TESTING.md`/`docs/CHANGELOG.md`.

## Deferred functionality
- Streaming UI, persistence (S5), profiles (S6), functional MVVM chat (S7), standalone UX (S8), context injection (S9), higher-level headless API (S10), structured output (S11), sample integration (S12), tools/agents/permissions/audit (S13-S17), attachments/dictation (S18), hardening/packaging (S19-S21), FieldNote integration (S22).

## Next action / acceptance gate
- External review of S4.1. Do not start S5 until S4/S4.1 are accepted and the next slice is explicitly authorized.
- If a fresh session must continue pre-acceptance work, read this file plus `docs/PROJECT_STATE.md`, `docs/ARCHITECTURE.md` (S4 section), and `docs/TESTING.md` (S4.1 section).
