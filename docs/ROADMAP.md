# Roadmap - LocalAI Toolkit

Slices are sequential; later boundaries are provisional and refined at review. No slice advances without authorization.

| Slice | Focus | Status |
|---|---|---|
| S0 | Foundation: solution, projects, build/test config, minimal WPF shells, governance docs | Externally accepted |
| S1 | Provider abstraction in Core + Ollama connectivity (non-streaming) | Externally accepted |
| S2 | Automated hardware/model benchmarks on target machine (baseline `qwen2.5:7b`; further manual model selection deferred) | Externally accepted |
| S3 | Provider hardening (config, errors, timeouts, health checks) | Externally accepted (incl. S3.1 review corrections) |
| S4 | Reusable streaming chat (Core + provider) | Externally accepted (incl. S4.1 review corrections) |
| S5 | Conversation persistence | Externally accepted |
| S6 | Profiles (model/system prompt/parameters) | Externally accepted |
| S7 | Embeddable WPF chat control (functional MVVM) | Externally accepted |
| S8 | Standalone assistant (composition, UX polish) | Externally accepted |
| S9 | Host context injection | Externally accepted |
| S10 | Headless programmatic requests | Externally accepted |
| S11 | Structured output | Externally accepted |
| S12 | Sample host integration demonstrating embedding/headless use | Externally accepted |
| S13 | Agent tool abstractions | Externally accepted |
| S14 | Tool permission enforcement | Externally accepted (incl. S14.1 corrections) |
| S15 | Approval flow | Externally accepted (incl. S15.1/S15.2) |
| S16 | Controlled host-authorized tool execution | Accepted for progression at `a57af85` |
| S17 | Persistent tool execution audit | Accepted for progression at `1ec208d` |
| S18 | Attachments + offline dictation (scoped) | S18.1 implemented, pending external review. S18.2 planned. |
| S19 | Optimization / performance hardening | Planned |
| S20 | NuGet packaging | Planned |
| S21 | Documentation/production readiness | Planned |
| S22 | FieldNote production integration | Planned |

Notes:
- S2 results may adjust model/parameters but not core architecture.
- Agent/documents projects created only when their slice requires them; `LocalAI.Storage` was added in S5.
- Remote-capable design is configuration-only until explicit authorization and security controls are implemented.
