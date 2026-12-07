# Requirements — LocalAI Toolkit

Status legend: **[C]** current slice scope / implemented foundation, **[F]** future slice.

## Functional

### Core / abstraction
- **FR-01 [F/S1]** Provide provider-independent abstractions for chat/request execution in LocalAI.Core.
- **FR-02 [F/S1]** Support Ollama as the initial provider via LocalAI.Providers.Ollama.
- **FR-03 [F/S1]** Support initial model qwen3:4b (configurable).
- **FR-04 [F/S4+]** Support streaming responses.
- **FR-05 [F/S4+]** Support cancellation of in-flight requests.
- **FR-06 [F/S5]** Support conversation persistence.
- **FR-07 [F/S6]** Support profiles (model/system prompt/parameters).
- **FR-08 [F/S9]** Support host-provided context injection.
- **FR-09 [F/S10]** Support headless programmatic AI access (no UI dependency).
- **FR-10 [F/S11]** Support structured output.
- **FR-11 [F/S13-16]** Support agent tools with permission enforcement and approval flow.
- **FR-12 [F/S17]** Support audit logging.
- **FR-13 [F/S18]** Support attachments.
- **FR-14 [F/S18+]** Support offline dictation (scope to be confirmed).

### UI / hosts
- **FR-20 [C/S0]** Provide an embeddable WPF chat control library (LocalAI.Chat.Wpf) with a launchable placeholder shell.
- **FR-21 [C/S0]** Provide a standalone WPF assistant host (LocalAI.Standalone).
- **FR-22 [C/S0]** Provide an independent sample host (LocalAI.SampleHost) consuming the same reusable libraries.
- **FR-23 [F/S4-8]** Provide functional chat UI (send/receive, history, streaming) in the embeddable control and standalone host.

### Packaging / integration
- **FR-30 [F/S20]** Package reusable libraries as NuGet packages.
- **FR-31 [F/S22]** Support FieldNote as first production integration.

## Nonfunctional
- **NFR-01 [C]** Target platform: Windows 11, 16 GB RAM, integrated graphics.
- **NFR-02 [C]** Local-first; no required cloud services, subscriptions, or token fees.
- **NFR-03 [C]** .NET 10 LTS, C#, WPF, MVVM.
- **NFR-04 [C]** Reusable libraries are application-agnostic; no provider-specific logic in LocalAI.Core or LocalAI.Chat.Wpf.
- **NFR-05 [C]** No application-specific domain logic in reusable libraries.
- **NFR-06 [C]** Minimal dependencies; no unnecessary frameworks or placeholder abstractions.
- **NFR-07 [C]** No secrets, proprietary company data, or generated build artifacts in Git.
- **NFR-08 [C]** Deterministic builds, nullable enabled, implicit usings, centralized package versions.
- **NFR-09 [F]** Acceptable responsiveness on target hardware (validated in S2 benchmarks).
- **NFR-10 [C]** Testable modular architecture; meaningful automated tests.
