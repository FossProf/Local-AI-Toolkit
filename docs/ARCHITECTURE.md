# Architecture - LocalAI Toolkit

## Module responsibilities

| Project | Target | Responsibility | References |
|---|---|---|---|
| `LocalAI.Core` | `net10.0` | Provider- and UI-independent abstractions/contracts/models (chat request/response/messages/options/metrics, provider interface). No provider/UI/app deps. | (none) |
| `LocalAI.Providers.Ollama` | `net10.0` | Ollama implementation of Core abstractions; HTTP/local-runtime integration. | `LocalAI.Core` |
| `LocalAI.Chat.Wpf` | `net10.0-windows` | Embeddable WPF chat control (MVVM). Consumes Core abstractions only. | `LocalAI.Core` |
| `LocalAI.Standalone` | `net10.0-windows` | Standalone assistant composition root / WPF executable. Wires provider + chat control. | `LocalAI.Chat.Wpf`, `LocalAI.Core`, `LocalAI.Providers.Ollama` |
| `LocalAI.SampleHost` | `net10.0-windows` | Independent sample WPF host demonstrating embedding; no dependency on Standalone. | `LocalAI.Chat.Wpf`, `LocalAI.Core`, `LocalAI.Providers.Ollama` |
| `LocalAI.Core.Tests` | `net10.0` | Unit/architecture tests for Core. | `LocalAI.Core` |
| `LocalAI.Providers.Ollama.Tests` | `net10.0` | Unit/architecture tests for Ollama provider (mocked HTTP + opt-in live smoke). | `LocalAI.Providers.Ollama`, `LocalAI.Core` |

Future (when required): `LocalAI.Agent`, `LocalAI.Storage`, `LocalAI.Documents` - each added only at the slice that needs them, respecting the same dependency rules.

## Dependency rules (enforced by structure/tests)
- `LocalAI.Core` references no other solution project and has no provider/UI framework deps.
- `LocalAI.Chat.Wpf` references only `LocalAI.Core` (no provider, no host).
- `LocalAI.Providers.*` reference only `LocalAI.Core`.
- Hosts compose; reusable libraries do not reference hosts.
- No circular dependencies.
- No application-specific domain logic in reusable libraries.

## S1 public contracts (Core)
- `IChatProvider` (`ProviderId`, `SendChatAsync`, `ListModelsAsync`, `IsModelAvailableAsync`).
- `ChatRequest` (`Messages`, `Model?`, `Options?`), `ChatMessage` (`Role`, `Content`), `ChatRole`.
- `ChatRequestOptions` (Temperature, ContextWindow, MaxOutputTokens, KeepAlive).
- `ChatResponse` (`Content`, `Model`, `Status`, `FinishReason?`, `Usage?`, `Timing?`, `IsSuccess`).
- `ChatCompletionStatus` (`Completed`, `LengthLimited`, `Failed`); length-limited is not represented as successful natural completion.
- `UsageMetrics`, `TimingMetrics`, `ModelInfo`, `AiProviderException`.

## S1 Ollama provider
- `OllamaChatProvider` implements `IChatProvider` over `HttpClient` (`/api/tags`, `/api/chat` with `stream=false`).
- `OllamaOptions` configures endpoint/model/defaults. Defaults: `http://127.0.0.1:11434`, `qwen2.5:7b`, temp 0.1, ctx 4096, keep_alive 15m, stream false.
- Maps ordered messages/options, response content, done_reason, token counts, duration metrics. Propagates cancellation.
- Basic handling for HTTP/connection/malformed/incomplete/missing-model errors.
- Security: loopback-only endpoint enforced (constructor + request); redirects rejected/not followed. No silent external transfer/fallback.

## Local runtime / baseline configuration
- Local-first, remote-capable by configuration. Default endpoint is local: `http://127.0.0.1:11434` (configurable). S1 restricts actual requests to loopback until explicit authorization and future security controls exist.
- No required cloud services, no automatic external data transfer, no remote infrastructure, no commercial provider implementation.
- Provider baseline: Ollama `0.40.21`. Default development model: `qwen2.5:7b` (configurable).
- Target hardware: Windows 11, Intel i3-1215U, 16 GB RAM, CPU inference.
- Measured baseline (manual, pre-S1): 5.1 GB allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue. Not production-qualified. S2 retains automated benchmarking.

## Isolation & security boundaries
- Provider specifics isolated behind Core abstractions in provider projects.
- UI isolated in `LocalAI.Chat.Wpf`; headless consumers use Core only.
- Secrets/credentials never stored in repo; endpoints configured per-environment.
- Agent/tool execution (future) will be permission-gated and audited; boundaries defined before implementation.

## Build/config
- `global.json` pins .NET 10 SDK (`10.0.100`, latestFeature roll-forward).
- `Directory.Build.props` / `Directory.Packages.props` centralize settings and versions.
- Nullable + implicit usings enabled; deterministic builds.
