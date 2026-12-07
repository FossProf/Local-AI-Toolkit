# Project State - LocalAI Toolkit

## Current slice
- **Slice:** S1 - Provider abstraction / Ollama connectivity
- **Status:** Implemented (pending external review)

## S0/S0.1 status
- S0/S0.1: **Externally accepted** (2026-12-07). KI-002 resolved via user-confirmed desktop verification (both WPF shells launched manually).

## Implementation status
- S0: Solution structure, build config, minimal WPF shells, governance docs.
- S1: Provider-independent Core contracts (`IChatProvider`, chat request/response/models/options/metrics). Ollama provider (`OllamaChatProvider`) implementing Core over `HttpClient` with configurable endpoint/model/options, ordered message mapping, `/api/tags` model discovery, `/api/chat` (non-streaming), cancellation, basic error handling, and loopback endpoint enforcement. Deterministic mocked-HTTP tests + opt-in live Ollama smoke test.

## Baseline (recorded from external review; not production-qualified)
- Provider/runtime: Ollama `0.40.21`, default endpoint `http://127.0.0.1:11434` (configurable; S1 enforces loopback only).
- Default development model: `qwen2.5:7b` (configurable).
- Defaults: `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1, streaming when implemented (S1 non-streaming).
- Target hardware: i3-1215U, 16 GB RAM, CPU inference.
- Measured (pre-S1 manual baseline): 5.1 GB model allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue observed. Not production-qualified.
- S2 retains automated benchmarking; further manual model selection deferred.

## Acceptance status (S1)
- Core has provider-independent chat abstractions: **met (pending review)**
- Ollama provider implements Core contracts via HttpClient: **met (pending review)**
- Configurable endpoint/model/options; defaults match spec: **met (pending review)**
- Ordered messages, cancellation, metrics, status mapping: **met (verified by tests)**
- Non-loopback endpoint rejected / no redirect bypass: **met (verified by tests)**
- Debug/Release builds successful: **met (verified)**
- Unit tests passing: **met (verified)**
- Opt-in live integration smoke test: **met (executed; see CHANGELOG/TESTING notes for recorded result)**
- No streaming/UI/persistence/agents/benchmark harness added: **met**
- S1 marked implemented/pending external review: **met**

## Next slice
- S2 - Automated hardware/model benchmarks (NOT started; awaits authorization)

## Blockers / pending
- KI-001: .NET 10 SDK not installed system-wide; local `.dotnet/` SDK workaround used (gitignored).
