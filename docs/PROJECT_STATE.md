# Project State - LocalAI Toolkit

## Current slice
- **Slice:** S2.1 - Benchmark harness external review corrections
- **Status:** Implemented (pending external review)

## S0/S0.1/S1/S2 status
- S0/S0.1: **Externally accepted** (2026-12-07). KI-002 resolved via user-confirmed desktop verification.
- S1/S1.1: **Externally accepted** (baseline for S2).
- S2: Conditionally accepted; S2.1 corrections applied (pending external review).

## Implementation status
- S0: Solution structure, build config, minimal WPF shells, governance docs.
- S1/S1.1: Provider-independent Core contracts + Ollama provider (non-streaming) + mocked tests + opt-in live smoke; S1.1 hardening/concurrency/precedence/error-handling fixes.
- S2/S2.1: CLI benchmark harness (tools/LocalAI.Benchmarks) with deterministic synthetic fixtures, provider-independent execution/evaluation via IChatProvider, isolated Ollama diagnostics, JSON/CSV/Markdown reports. S2.1 adds explicit exit codes/classification, residency evidence, unsupported-case handling, diagnostics hardening, resource disposal, aggregation denominators, and artifact-integrity fixes.

## Baseline (recorded from external review; not production-qualified)
- Provider/runtime: Ollama 0.40.21, default endpoint http://127.0.0.1:11434 (loopback-only enforced for provider/diagnostics).
- Default development model: qwen2.5:7b (configurable).
- Defaults: num_ctx=4096, temperature=0.1, keep_alive=15m, concurrency=1 (instance-level), streaming deferred.
- Target hardware: i3-1215U, 16 GB RAM, CPU inference.
- Measured (pre-S1 manual baseline, recorded): 5.1 GB model allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue observed. Keep-alive during that historical measurement was 5m (corrected record); current development default is 15m. Not production-qualified.
- S2.1 compact live benchmark (actual, 2026-12-08, local Ollama, qwen2.5:7b, warm, 1 warmup + 2 measured reps, timeout 120s, temp 0.1, ctx 4096, keep_alive 15m, suite core-quality-v1): 16 runs recorded (1 warmup + 15 measured). Transport success 14/15; generation completed 12/15; task pass/fail 10/2 (eligible denominator 12); manual review required 2; unsupported 1 (streaming-ttft, not executed); unevaluated 0; infra failures 0; cancelled 0; timed out 0. Category task pass rates (eligible only): classification 1.0, constraint 0.0, extraction 1.0, inspection n/a (manual-review only), instruction 1.0, json 1.0, reliability 1.0, streaming n/a (unsupported). Observed failures: forbidden-content (2/2, model included "cloud"); inspection-summary manual review required (2/2 automated checks passed, not final semantic pass). Median successful wall ms / tok/s: classification 3168.8/4.92, constraint 5420.3/3.95, extraction 1863.8/8.38, inspection 17255.5/3.92, instruction 1412.7/4.54, json 6043.7/4.11, truncation 6135.6/4.12.
- S2.1 verified cold probe (actual, 2026-12-08, qwen2.5:7b, --mode cold --verify-cold --warmups 0 --repetitions 1 --case exact-echo): requested=cold; observed=verified-cold (model not listed in /api/ps after unload); load_ms=11287.1309; total 12860.3871ms; eval 1056.1688ms; 4.735 tok/s; task passed. Not a benchmark comparison.
- S2.1 infrastructure-failure checks (actual): unavailable endpoint (127.0.0.1:11435, 2s timeout) produced timed-out unevaluated run and exit code 1; missing model (definitely-not-installed-model) produced infrastructure failure and exit code 1; reports persisted.

## Acceptance status (S2.1)
- R01 exit semantics: met (verified by code + manual scenarios)
- R02 result classification: met (verified by tests/code)
- R03 execution state/residency: met (verified by tests/code + live cold probe)
- R04 unsupported capabilities: met (verified by tests/fixture)
- R05 diagnostics security: met (verified by code; loopback/no-redirect/no-proxy/no creds/no handler injection)
- R06 resource lifecycle: met (verified by code; README disposal example corrected)
- R07 reliability/cancellation/validation: met (verified by tests)
- R08 live verification/docs: met (actual compact run + sanitized summary committed)
- R09 artifact integrity: met (verified by tests/code)
- R10 aggregation/denominators: met (verified by tests/code)
- Debug/Release builds successful: met (verified)
- Deterministic tests passing: met (verified)

## Next slice
- S3 - Chat UI and session features (NOT started; awaits authorization)

## Blockers / pending
- KI-001: .NET 10 SDK not installed system-wide; local .dotnet/ SDK workaround used (gitignored).
- S2.1 remains pending external review (no self-approval).
