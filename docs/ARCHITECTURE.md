# Architecture - LocalAI Toolkit

## Module responsibilities

| Project | Target | Responsibility | References |
|---|---|---|---|
| `LocalAI.Core` | `net10.0` | Provider- and UI-independent abstractions, contracts, domain-neutral primitives (requests, messages, options). No provider/UI/app deps. | (none) |
| `LocalAI.Providers.Ollama` | `net10.0` | Ollama implementation of Core abstractions; HTTP/local-runtime integration. | `LocalAI.Core` |
| `LocalAI.Chat.Wpf` | `net10.0-windows` | Embeddable WPF chat control (MVVM). Consumes Core abstractions only. | `LocalAI.Core` |
| `LocalAI.Standalone` | `net10.0-windows` | Standalone assistant composition root / WPF executable. Wires provider + chat control. | `LocalAI.Chat.Wpf`, `LocalAI.Core`, `LocalAI.Providers.Ollama` |
| `LocalAI.SampleHost` | `net10.0-windows` | Independent sample WPF host demonstrating embedding; no dependency on Standalone. | `LocalAI.Chat.Wpf`, `LocalAI.Core`, `LocalAI.Providers.Ollama` |
| `LocalAI.Core.Tests` | `net10.0` | Unit/architecture tests for Core. | `LocalAI.Core` |
| `LocalAI.Providers.Ollama.Tests` | `net10.0` | Unit/architecture tests for Ollama provider. | `LocalAI.Providers.Ollama`, `LocalAI.Core` |

Future (when required): `LocalAI.Agent`, `LocalAI.Storage`, `LocalAI.Documents` - each added only at the slice that needs them, respecting the same dependency rules.

## Dependency rules (enforced by structure/tests)
- `LocalAI.Core` references no other solution project.
- `LocalAI.Chat.Wpf` references only `LocalAI.Core` (no provider, no host).
- `LocalAI.Providers.*` reference only `LocalAI.Core`.
- Hosts compose; reusable libraries do not reference hosts.
- No circular dependencies.
- No application-specific domain logic in reusable libraries.

## Local runtime / baseline configuration
- Local-first, remote-capable by configuration. Default endpoint is local: `http://127.0.0.1:11434` (configurable). No required cloud services, no automatic external data transfer, no remote infrastructure, and no commercial provider implementation.
- Remote endpoint use requires explicit authorization and future security controls (not implemented in S0).
- Provider baseline (S0 external review): Ollama `0.40.21`.
- Default development model: `qwen2.5:7b` (configurable).
- Baseline defaults: `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1, streaming when implemented.
- Target hardware: Windows 11, Intel i3-1215U, 16 GB RAM, CPU inference.
- Measured baseline (manual, Ollama, `qwen2.5:7b`, default settings above): model allocation 5.1 GB; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output across runs; minor factual fidelity issue observed. Not production-qualified. S2 retains automated benchmarking; further manual model selection deferred.

## Isolation & security boundaries
- Provider specifics isolated behind Core abstractions in provider projects.
- UI isolated in `LocalAI.Chat.Wpf`; headless consumers use Core only.
- Secrets/credentials never stored in repo; endpoints configured per-environment.
- Agent/tool execution (future) will be permission-gated and audited; boundaries defined before implementation.

## Build/config
- `global.json` pins .NET 10 SDK (`10.0.100`, latestFeature roll-forward).
- `Directory.Build.props` / `Directory.Packages.props` centralize settings and versions.
- Nullable + implicit usings enabled; deterministic builds.
