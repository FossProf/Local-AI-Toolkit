# Changelog — LocalAI Toolkit

## [Unreleased]

### Added (S0 — Foundation, pending review)
- Initial solution LocalAI.Toolkit.sln with projects: LocalAI.Core, LocalAI.Providers.Ollama, LocalAI.Chat.Wpf, LocalAI.Standalone, LocalAI.SampleHost, LocalAI.Core.Tests, LocalAI.Providers.Ollama.Tests.
- Centralized build config: global.json (pins .NET 10 SDK 10.0.100), Directory.Build.props, Directory.Packages.props, .editorconfig.
- Minimal WPF shells for Standalone ("LocalAI Toolkit — Standalone") and Sample Host ("LocalAI Toolkit — Sample Host").
- Placeholder embeddable ChatControl in LocalAI.Chat.Wpf.
- Architecture dependency tests.
- Governance/documentation: AGENTS.md, README.md, docs/* (charter, requirements, architecture, roadmap, project state, decisions, known issues, testing, changelog).
- .gitignore updated to exclude local .dotnet/ SDK install.

### Notes
- No AI inference, chat functionality, persistence, or agent implementation.
- S0 status: implemented, pending external review.
