# Decisions — LocalAI Toolkit

## D-001 — Solution format: .sln
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Use classic LocalAI.Toolkit.sln.
- **Rationale:** Universally supported by installed .NET tooling; .slnx support varies by SDK/tooling version and is not required. Spec allows .slnx only if justified by installed tooling.

## D-002 — .NET 10 SDK pin with local install
- **Date:** 2026-12-07
- **Status:** Accepted (deviation recorded)
- **Decision:** Pin SDK to 10.0.100 with ollForward: latestFeature in global.json. A local copy of SDK 10.0.100 was installed into .dotnet/ (gitignored) because only .NET 9 SDKs were installed system-wide while a .NET 10 runtime was present.
- **Rationale:** S0 requires .NET 10 LTS and a pinned compatible SDK. Installing a local SDK is the least-invasive way to meet the requirement without modifying system-wide machine state. The .dotnet/ folder is gitignored.
- **Impact:** Build/test commands must use .\.dotnet\dotnet.exe (or a shell with that SDK on PATH) on this machine unless/until a system-wide .NET 10 SDK is installed.

## D-003 — Centralized build/package management
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Use Directory.Build.props for shared properties and Directory.Packages.props for centralized package versions.
- **Rationale:** Conventional, reduces drift, meets S0 requirement.

## D-004 — Minimal S0 scaffolding (no speculative abstractions)
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Create only the projects/markers required for S0 (a ToolkitInfo marker in Core, an OllamaProviderInfo marker in provider, a placeholder ChatControl). No interfaces, DI containers, or framework packages.
- **Rationale:** Spec forbids unnecessary frameworks/placeholder abstractions and defers speculative interfaces until their implementation slice.

## D-005 — Architecture boundary tests
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Add reflection-based dependency tests verifying Core has no LocalAI.* references and Ollama references Core but not WPF/hosts.
- **Rationale:** Meaningful, low-cost enforcement of stated architecture rules; avoids tautological tests.

## D-006 — Preserve pre-existing repo files
- **Date:** 2026-12-07
- **Status:** Accepted
- **Decision:** Preserved existing README.md and .gitattributes (updated README to meet S0 content). Overwrote AGENTS.md to match the required standing instructions.
- **Rationale:** User-instruction to preserve existing user changes; AGENTS.md content was explicitly specified by the task.
