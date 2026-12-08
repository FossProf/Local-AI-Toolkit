# Project State - LocalAI Toolkit

## Current slice
- **Slice:** S2.2 - Benchmark residency/result-integrity corrections
- **Status:** Implemented (pending external review)

## S0/S0.1/S1/S2 status
- S0/S0.1: **Externally accepted** (2026-12-07). KI-002 resolved via user-confirmed desktop verification.
- S1/S1.1: **Externally accepted** (baseline for S2).
- S2: **Conditionally accepted** (external review). S2.1 corrections implemented (pending external review). S2.2 residency/result-integrity corrections implemented (pending external review).

## Implementation status
- S0: Solution structure, build config, minimal WPF shells, governance docs.
- S1/S1.1: Provider-independent Core contracts + Ollama provider (non-streaming) + mocked tests + opt-in live smoke; S1.1 hardening/concurrency/precedence/error-handling fixes.
- S2/S2.1: CLI benchmark harness (tools/LocalAI.Benchmarks) with deterministic synthetic fixtures, provider-independent execution/evaluation via IChatProvider, isolated Ollama diagnostics, JSON/CSV/Markdown reports. S2.1 adds explicit exit codes/classification, residency evidence, unsupported-case handling, diagnostics hardening, resource disposal, aggregation denominators, and artifact-integrity fixes.
- S2.2: Residency observed immediately before each measured inference request; cold prep/verify per measured cold repetition; warmup success does not establish measured-run residency; unsupported cases do not trigger model load/unload/inference; performance aggregates separate observed residency states; artifact writes use atomic no-overwrite creation; partial completed run records persisted on cancellation/unexpected execution failure (exit 130 retained for user cancellation).

## Baseline (recorded from external review; not production-qualified)
- Provider/runtime: Ollama 0.40.21, default endpoint http://127.0.0.1:11434 (loopback-only enforced for provider/diagnostics).
- Default development model: qwen2.5:7b (configurable).
- Defaults: num_ctx=4096, temperature=0.1, keep_alive=15m, concurrency=1 (instance-level), streaming deferred.
- Target hardware: i3-1215U, 16 GB RAM, CPU inference.
- Measured (pre-S1 manual baseline, recorded): 5.1 GB model allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue observed. Keep-alive during that historical measurement was 5m (corrected record); current development default is 15m. Not production-qualified.
- S2.1 compact live benchmark (actual, 2026-12-08, local Ollama, qwen2.5:7b, warm, 1 warmup + 2 measured reps, timeout 120s, temp 0.1, ctx 4096, keep_alive 15m, suite core-quality-v1): 16 total run records (1 warmup + 15 measured). Measured-only: transport success 14/15; generation completed 12/15; task pass/fail 10/2 (eligible denominator 12); manual review required 2; unsupported 1 (streaming-ttft, not executed); unevaluated 0; infra failures 0; cancelled 0; timed out 0. Category task pass rates (eligible only): classification 1.0, constraint 0.0, extraction 1.0, inspection n/a (manual-review only), instruction 1.0, json 1.0, reliability 1.0, streaming n/a (unsupported). Observed failures: forbidden-content (2/2, model included "cloud"); inspection-summary manual review required (2/2 automated checks passed, not final semantic pass). Median successful wall ms / tok/s: classification 3168.8/4.92, constraint 5420.3/3.95, extraction 1863.8/8.38, inspection 17255.5/3.92, instruction 1412.7/4.54, json 6043.7/4.11, truncation 6135.6/4.12. **Residency evidence note:** S2.1 recorded requested mode plus observed residency evidence available at that time; S2.2 tightens this by observing residency immediately before each measured inference request and separating performance aggregates by observed residency state. Prior S2.1 residency evidence should be treated as historical/pre-S2.2.
- S2.1 verified cold probe (actual, 2026-12-08, qwen2.5:7b, --mode cold --verify-cold --warmups 0 --repetitions 1 --case exact-echo): requested=cold; observed=verified-cold (model not listed in /api/ps after unload); load_ms=11287.1309; total 12860.3871ms; eval 1056.1688ms; 4.735 tok/s; task passed. Not a benchmark comparison. Historical/pre-S2.2 residency observation method.
- S2.1 infrastructure-failure checks (actual): unavailable endpoint (127.0.0.1:11435, 2s timeout) produced timed-out unevaluated run and exit code 1; missing model (definitely-not-installed-model) produced infrastructure failure and exit code 1; reports persisted.
- S2.2 live verification (actual, 2026-12-08, local Ollama, qwen2.5:7b, `exact-echo` only, no full quality-suite rerun, no additional models; temp output not committed):
  - Warm (`--mode warm --warmups 0 --repetitions 2 --case exact-echo`): 2 measured reps, 2/2 pass. Rep1: `requestedMode=warm`, `observedResidencyState=not-loaded`, evidence "observed via /api/ps before measured warm run", `loadMs=18029.1347`, `wallClockMs=22548.2431`, pass. Rep2: `observedResidencyState=loaded`, same evidence pattern, `loadMs=35.7574`, `wallClockMs=2685.2517`, pass.
  - Cold verified evidence (`--mode cold --verify-cold --warmups 0 --repetitions 1 --case exact-echo`): 1 measured rep, pass. Rep1: `requestedMode=cold`, `observedResidencyState=verified-cold`, evidence "model not listed in /api/ps after unload", `loadMs=10177.8635`, `wallClockMs=14580.4`, pass.
  - Cold batch deviation (`--mode cold --verify-cold --warmups 0 --repetitions 2 --case exact-echo`): 2 measured reps, both task-pass but only rep1 verified-cold. Rep1: `observedResidencyState=verified-cold`, evidence "model not listed in /api/ps after unload", `loadMs=14375.8913`, `wallClockMs=20255.504`, pass. Rep2: `observedResidencyState=unverified`, evidence "model still listed in /api/ps after unload", `loadMs=37.3843`, `wallClockMs=1961.9843`, pass (not counted as verified-cold evidence). Requirement met by 2 verified-cold measured exact-echo reps total (batch rep1 + extra single-rep run).

## Acceptance status (S2.2)
- R01 residency evidence per measured request: met (verified by deterministic tests + live evidence)
- R02 observed-residency-separated aggregates: met (verified by deterministic tests/code)
- R03 partial-result persistence on cancellation/failure: met (verified by deterministic test; exit 130 retained)
- R04 atomic no-overwrite artifact creation: met (verified by code/tests; FileMode.CreateNew)
- R05 docs reconciliation: met (this update; pending external review)
- Debug/Release builds successful: met (verified)
- Deterministic tests passing: met (verified)

## Next slice
- S3 - Provider hardening (config, errors, timeouts, health checks) (NOT started; awaits authorization)

## Blockers / pending
- KI-001: .NET 10 SDK not installed system-wide; local .dotnet/ SDK workaround used (gitignored).
- S2.2 remains pending external review (no self-approval).
