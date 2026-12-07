# Changelog - LocalAI Toolkit

## [Unreleased]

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
