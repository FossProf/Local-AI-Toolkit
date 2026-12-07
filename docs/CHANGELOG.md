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

### Added (S1 - Provider abstraction / Ollama connectivity, pending external review)
- Core provider-agnostic contracts/models: `IChatProvider`, `ChatRequest`, `ChatMessage`/`ChatRole`, `ChatRequestOptions`, `ChatResponse`/`ChatCompletionStatus`, `UsageMetrics`, `TimingMetrics`, `ModelInfo`, `AiProviderException`.
- `OllamaChatProvider` (HttpClient) implementing Core: `POST /api/chat` (`stream=false`), `GET /api/tags`, model availability check, configurable endpoint/model/options, ordered message mapping, keep-alive/temperature/context/max-token options, response/metrics mapping, cancellation propagation, basic HTTP/connection/malformed/incomplete/missing-model handling.
- Security controls: loopback-only endpoint enforcement (constructor + per request), redirect rejection/no-follow.
- Deterministic mocked-HTTP unit tests + opt-in live Ollama smoke tests (`Category=Live`, `LOCALAI_RUN_LIVE_TESTS=1`).

### Notes
- No streaming, functional chat UI, persistence, profiles, agents, tools, structured output, or benchmark harness.
- Length-limited output is mapped as `LengthLimited` (not successful natural completion).
- S1 status: implemented, pending external review.
