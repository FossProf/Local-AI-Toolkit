# Changelog - LocalAI Toolkit

## [Unreleased]

### Added (S0 - Foundation, conditionally accepted; runtime verification pending)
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
- Documented accepted `.sln` format, local SDK workaround (D-002), and omitted optional CI property (D-007). Retained KI-002.
- Corrected README/TESTING PowerShell/Markdown formatting.

### Notes
- No AI inference, chat functionality, persistence, or agent implementation.
- S0 status: conditionally accepted pending WPF runtime verification (KI-002).
