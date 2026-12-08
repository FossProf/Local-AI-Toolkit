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
& $dotnet test LocalAI.Toolkit.sln -c Release --no-build --filter "Category!=Live"
```

## Opt-in live Ollama smoke test (not required for normal unit tests)
Requires a running local Ollama instance and model `qwen2.5:7b` already installed. Does not install models.

```powershell
$env:LOCALAI_RUN_LIVE_TESTS = "1"
dotnet test tests/LocalAI.Providers.Ollama.Tests/LocalAI.Providers.Ollama.Tests.csproj -c Release --no-build --filter "Category=Live" --logger "console;verbosity=detailed"
Remove-Item Env:\LOCALAI_RUN_LIVE_TESTS
```

Live tests are `[SkippableFact]` and skip when `LOCALAI_RUN_LIVE_TESTS!=1`; default deterministic runs exclude `Category=Live`.

## Manual runtime verification (S0)
User-confirmed desktop launch verification completed for both shells (KI-002 resolved).

## What is tested (S1.1)
- `LocalAI.Core.Tests`: model/contract behavior (status/metrics/defaults) + architecture rule (Core references no other `LocalAI.*` projects / no UI framework refs).
- `LocalAI.Providers.Ollama.Tests`: mocked-HTTP deterministic tests for request serialization/message ordering, option precedence (partial override inherits provider defaults), configurable options/model, success mapping, model discovery, token/duration metrics, natural stop vs length truncation, HTTP/connection failures, invalid/incomplete response, missing model, malformed/non-JSON/array error bodies, null/missing model inventory, cancellation, loopback/remote/credential/scheme endpoint rejection, redirect rejection, instance concurrency limit + cancelled-wait slot release, reasoning-content separation, and dependency boundaries. Opt-in live smoke/cancellation tests (gated by `LOCALAI_RUN_LIVE_TESTS=1`).

## Verification policy
- Do not claim tests/builds passed unless the command was executed and exit code observed.
- Report environment-limited checks as pending with reason.
- Never fabricate results.

## S2.1 benchmark harness verification (2026-12-08)
- Restore: PASS (dotnet restore LocalAI.Toolkit.sln)
- Build: PASS Debug/Release (dotnet build LocalAI.Toolkit.sln -c Debug --no-restore; -c Release --no-restore)
- Tests (deterministic): PASS
  - LocalAI.Core.Tests: 7 passed
  - LocalAI.Providers.Ollama.Tests (--filter "Category!=Live"): 35 passed
  - LocalAI.Benchmarks.Tests: 10 passed
- CLI help: PASS (dotnet run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- --help)
- Live compact benchmark (actual, qwen2.5:7b, warm 1 warmup + 2 measured reps): 15 measured, 10 pass / 2 fail / 2 manual review / 1 unsupported / 0 unevaluated / 0 infra / 0 cancelled / 0 timeout. Sanitized summary: docs/benchmarks/2026-12-08-s2.1-qwen2.5-7b-warm-summary.md.
- Live cold probe (actual): verified-cold, load 11287.1309ms, total 12860.3871ms, 4.735 tok/s, pass.
- Infra failure checks (actual): unavailable endpoint -> exit 1, timed-out unevaluated result persisted; missing model -> exit 1, infrastructure failure persisted.
- Exit codes: 0 executed (incl. model-quality failures), 1 infrastructure/execution failure, 2 invalid config, 130 cancelled.

## S3 provider hardening verification (2026-12-08)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`)
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`)
- Tests (deterministic): PASS
  - `LocalAI.Core.Tests` (Release): 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`--filter "Category!=Live"`, Release): 48 passed
  - `LocalAI.Benchmarks.Tests` (Release): 13 passed
- Live targeted S3 checks (actual, local Ollama, `qwen2.5:7b`): health/readiness ready (version 0.40.21); exact-echo completed (`Local AI operational.`); missing-model readiness reachable/not-ready; unavailable endpoint timeout/unreachable classification; 1ms inference deadline classified timeout; 1ms caller cancellation raised `TaskCanceledException`.
- Limitation: cold unload verification is best-effort via `/api/ps` and may report unverified when model remains listed.

## S3.1 provider reliability review corrections (2026-12-08)
- Restore: PASS (`dotnet restore LocalAI.Toolkit.sln`)
- Build: PASS Debug/Release (`dotnet build LocalAI.Toolkit.sln -c Debug --no-restore`; `-c Release --no-restore`), 0 errors (pre-existing analyzer warnings remain).
- Tests (deterministic, Release): PASS
  - `LocalAI.Core.Tests`: 7 passed
  - `LocalAI.Providers.Ollama.Tests` (`--filter "Category!=Live"`): 57 passed
  - `LocalAI.Benchmarks.Tests`: 15 passed
- Added coverage: exact disposal outcome for active/queued/concurrent admissions, deterministic post-dispose rejection, deferred resource release, caller-cancellation precedence over disposal; health partial failures (inventory failure preserves reachability, malformed version rejected, missing-model category, deadline-before-reachability timeout, caller cancellation); diagnostics completion/length-limited/failed/transport classification + readable enum serialization; benchmark provider-timeout classification/continuation/persisted results and exit code 1 (not 130).
- Live targeted S3.1 checks (actual, local Ollama, `qwen2.5:7b`, temp harness not committed): ready health `0.40.21`; missing-model `ModelUnavailable`; exact-echo completed (`Local AI operational.`); 1ms inference deadline `Timeout`; 1ms caller cancellation `TaskCanceledException`. No full benchmark rerun; no model installs.
