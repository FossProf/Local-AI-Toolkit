# Architecture — LocalAI Toolkit

## Module responsibilities

| Project | Target | Responsibility | References |
|---|---|---|---|
| LocalAI.Core | 
et10.0 | Provider- and UI-independent abstractions, contracts, domain-neutral primitives (requests, messages, options). No provider/UI/app deps. | (none) |
| LocalAI.Providers.Ollama | 
et10.0 | Ollama implementation of Core abstractions; HTTP/local runtime integration. | LocalAI.Core |
| LocalAI.Chat.Wpf | 
et10.0-windows | Embeddable WPF chat control (MVVM). Consumes Core abstractions only. | LocalAI.Core |
| LocalAI.Standalone | 
et10.0-windows | Standalone assistant composition root / WPF executable. Wires provider + chat control. | LocalAI.Chat.Wpf, LocalAI.Core, LocalAI.Providers.Ollama |
| LocalAI.SampleHost | 
et10.0-windows | Independent sample WPF host demonstrating embedding; no dependency on Standalone. | LocalAI.Chat.Wpf, LocalAI.Core, LocalAI.Providers.Ollama |
| LocalAI.Core.Tests | 
et10.0 | Unit/architecture tests for Core. | LocalAI.Core |
| LocalAI.Providers.Ollama.Tests | 
et10.0 | Unit/architecture tests for Ollama provider. | LocalAI.Providers.Ollama, LocalAI.Core |

Future (when required): LocalAI.Agent, LocalAI.Storage, LocalAI.Documents — each added only at the slice that needs them, respecting the same dependency rules.

## Dependency rules (enforced by structure/tests)
- LocalAI.Core references no other solution project.
- LocalAI.Chat.Wpf references only LocalAI.Core (no provider, no host).
- LocalAI.Providers.* reference only LocalAI.Core.
- Hosts compose; reusable libraries do not reference hosts.
- No circular dependencies.
- No application-specific domain logic in reusable libraries.

## Local runtime
- Ollama runs locally (default http://localhost:11434, configurable in S1+).
- Initial model: qwen3:4b. Model/runtime selection validated in S2 benchmarks.
- No required cloud services.

## Isolation & security boundaries
- Provider specifics isolated behind Core abstractions in provider projects.
- UI isolated in LocalAI.Chat.Wpf; headless consumers use Core only.
- Secrets/credentials never stored in repo; local runtime endpoints configured per-environment.
- Agent/tool execution (future) will be permission-gated and audited; boundaries defined before implementation.

## Build/config
- global.json pins .NET 10 SDK (10.0.100, latestFeature roll-forward).
- Directory.Build.props / Directory.Packages.props centralize settings and versions.
- Nullable + implicit usings enabled; deterministic builds.
