# Testing - LocalAI Toolkit

## Prerequisites
- .NET 10 SDK matching `global.json` (`10.0.100`, roll-forward latestFeature).
- On this machine (2026-12-07) a local SDK is installed at `.\.dotnet\` (gitignored); use `.\.dotnet\dotnet.exe` in commands below if no system .NET 10 SDK is present.

## Commands

```powershell
# From repo root
$dotnet = if (Test-Path .\.dotnet\dotnet.exe) { ".\.dotnet\dotnet.exe" } else { "dotnet" }

& $dotnet --info
& $dotnet restore LocalAI.Toolkit.sln
& $dotnet build LocalAI.Toolkit.sln -c Debug --no-restore
& $dotnet build LocalAI.Toolkit.sln -c Release --no-restore
& $dotnet test LocalAI.Toolkit.sln -c Release --no-build
```

## Manual runtime verification (pending, KI-002)
```powershell
dotnet run --project src/LocalAI.Standalone/LocalAI.Standalone.csproj
dotnet run --project src/LocalAI.SampleHost/LocalAI.SampleHost.csproj
```
Confirm windows appear with titles "LocalAI Toolkit — Standalone" and "LocalAI Toolkit — Sample Host".

## What is tested (S0)
- `LocalAI.Core.Tests`: marker sanity + architecture rule (Core references no other `LocalAI.*` projects).
- `LocalAI.Providers.Ollama.Tests`: marker sanity + architecture rule (Ollama references Core; does not reference WPF/hosts).

## Verification policy
- Do not claim tests/builds passed unless the command was executed and exit code observed.
- Report environment-limited checks (e.g., WPF runtime launch) as pending with reason.
- Never fabricate results.
