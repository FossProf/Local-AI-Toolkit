# LocalAI Toolkit

Reusable, local-first AI toolkit for .NET/WPF applications.

## Purpose
- Provide provider-independent core abstractions for local LLM access.
- Provide an embeddable WPF chat control (future slices).
- Provide a standalone assistant host and an independent sample host.

## Prerequisites
- Windows 11 (target platform)
- .NET 10 SDK (pinned via global.json; 10.0.100 with latestFeature roll-forward)
- For WPF build/run: Windows desktop targeting pack (included with .NET SDK on Windows)

## Build
`powershell
dotnet --info
dotnet restore LocalAI.Toolkit.sln
dotnet build LocalAI.Toolkit.sln -c Debug --no-restore
dotnet build LocalAI.Toolkit.sln -c Release --no-restore
`

## Test
`powershell
dotnet test LocalAI.Toolkit.sln -c Release --no-build
`

## Run
`powershell
dotnet run --project src/LocalAI.Standalone/LocalAI.Standalone.csproj
dotnet run --project src/LocalAI.SampleHost/LocalAI.SampleHost.csproj
`

## Documentation
- [Project Charter](docs/PROJECT_CHARTER.md)
- [Requirements](docs/REQUIREMENTS.md)
- [Architecture](docs/ARCHITECTURE.md)
- [Roadmap](docs/ROADMAP.md)
- [Project State](docs/PROJECT_STATE.md)
- [Decisions](docs/DECISIONS.md)
- [Known Issues](docs/KNOWN_ISSUES.md)
- [Testing](docs/TESTING.md)
- [Changelog](docs/CHANGELOG.md)

## Status
Slice 0 (foundation) implemented; pending external review. No AI inference or chat functionality is implemented yet.
