# Roadmap - LocalAI Toolkit

Slices are sequential; later boundaries are provisional and refined at review. No slice advances without authorization.

| Slice | Focus | Status |
|---|---|---|
| S0 | Foundation: solution, projects, build/test config, minimal WPF shells, governance docs | Externally accepted |
| S1 | Provider abstraction in Core + Ollama connectivity (non-streaming) | Externally accepted |
| S2 | Automated hardware/model benchmarks on target machine (baseline `qwen2.5:7b`; further manual model selection deferred) | Externally accepted |
| S3 | Provider hardening (config, errors, timeouts, health checks) | Externally accepted (incl. S3.1 review corrections) |
| S4 | Reusable streaming chat (Core + provider) | Externally accepted (incl. S4.1 review corrections) |
| S5 | Conversation persistence | Implemented; pending external review |
| S6 | Profiles (model/system prompt/parameters) | Planned |
| S7 | Embeddable WPF chat control (functional MVVM) | Planned |
| S8 | Standalone assistant (composition, UX polish) | Planned |
| S9 | Host context injection | Planned |
| S10 | Headless programmatic requests | Planned |
| S11 | Structured output | Planned |
| S12 | Sample host integration demonstrating embedding/headless use | Planned |
| S13 | Agent tool abstractions | Planned |
| S14 | Tool permission enforcement | Planned |
| S15 | Approval flow | Planned |
| S16 | Tool execution integration | Planned |
| S17 | Audit logging | Planned |
| S18 | Attachments + offline dictation (scoped) | Planned |
| S19 | Optimization / performance hardening | Planned |
| S20 | NuGet packaging | Planned |
| S21 | Documentation/production readiness | Planned |
| S22 | FieldNote production integration | Planned |

Notes:
- S2 results may adjust model/parameters but not core architecture.
- Agent/documents projects created only when their slice requires them; `LocalAI.Storage` was added in S5.
- Remote-capable design is configuration-only until explicit authorization and security controls are implemented.
