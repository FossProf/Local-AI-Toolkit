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

## Opt-in live Ollama smoke test (not required for normal unit tests)
Requires a running local Ollama instance and model `qwen2.5:7b` already installed. Does not install models.

```powershell
$env:LOCALAI_RUN_LIVE_TESTS = "1"
dotnet test tests/LocalAI.Providers.Ollama.Tests/LocalAI.Providers.Ollama.Tests.csproj -c Release --no-build --filter "Category=Live"
```

## Manual runtime verification (S0)
User-confirmed desktop launch verification completed for both shells (KI-002 resolved).

## What is tested (S1)
- `LocalAI.Core.Tests`: model/contract behavior (status/metrics/defaults) + architecture rule (Core references no other `LocalAI.*` projects / no UI framework refs).
- `LocalAI.Providers.Ollama.Tests`: mocked-HTTP deterministic tests for request serialization/message ordering, configurable options/model, success mapping, model discovery, token/duration metrics, natural stop vs length truncation, HTTP/connection failures, invalid/incomplete response, missing model, cancellation, non-loopback rejection, redirect rejection, and dependency boundaries. Opt-in live smoke tests (gated by `LOCALAI_RUN_LIVE_TESTS=1`).

## Verification policy
- Do not claim tests/builds passed unless the command was executed and exit code observed.
- Report environment-limited checks as pending with reason.
- Never fabricate results.
