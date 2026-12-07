# Project Charter - LocalAI Toolkit

## Purpose
Build a reusable, local-first (remote-capable by configuration) AI toolkit for .NET/WPF applications that provides embeddable chat UI and headless programmatic AI access without required cloud services, subscriptions, or token fees.

## Scope (initial)
- .NET 10 / C# / WPF / MVVM, targeting Windows 11 (i3-1215U, 16 GB RAM, CPU inference / integrated graphics).
- Reusable libraries: provider-independent core, provider implementations, embeddable WPF chat control.
- First provider: Ollama (0.40.21 baseline). Default endpoint: `http://127.0.0.1:11434` (configurable).
- Default development model: `qwen2.5:7b` (configurable). Baseline defaults: `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1, streaming when implemented.
- Consumers: standalone assistant (first), independent sample host (second), FieldNote (first production integration).
- Future capabilities: streaming, cancellation, conversation persistence, profiles, context injection, structured output, agent tools, permission enforcement, audit logging, attachments, offline dictation.

## Out of scope (current)
- Required cloud-hosted inference, paid API dependencies, or automatic external data transfer.
- Commercial provider implementation, remote infrastructure, or remote use without explicit authorization and future security controls.
- Premature agent/tooling, persistence, or UI features before their slices.
- Application-specific domain logic inside reusable libraries.

## Target users
- Developers embedding local AI chat/assistance into WPF applications.
- The standalone assistant end user (local, offline-capable).
- FieldNote integration (production consumer).

## Success criteria
- Modular solution builds and tests cleanly (Debug/Release).
- Clear architectural boundaries enforced by structure and tests.
- Reusable libraries remain provider- and application-agnostic where required.
- Standalone and sample host both run as independent WPF composition roots.
- Documented, reviewable slice-by-slice delivery with verified state.
