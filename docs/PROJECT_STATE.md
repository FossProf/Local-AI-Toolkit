# Project State - LocalAI Toolkit

## Current slice
- **Slice:** S3.1 - Provider reliability review corrections (R01-R07)
- **Status:** Implemented (pending external review)

## S0/S0.1/S1/S2 status
- S0/S0.1: **Externally accepted** (2026-12-07). KI-002 resolved via user-confirmed desktop verification.
- S1/S1.1: **Externally accepted** (baseline for S2).
- S2: **Externally accepted**. S2.1: **Externally accepted**. S2.2: **Externally accepted**. Historical benchmark evidence preserved; S2.1 residency evidence remains historical/pre-S2.2 where noted.

## Implementation status
- S0: Solution structure, build config, minimal WPF shells, governance docs.
- S1/S1.1: Provider-independent Core contracts + Ollama provider (non-streaming) + mocked tests + opt-in live smoke; S1.1 hardening/concurrency/precedence/error-handling fixes.
- S2/S2.1: CLI benchmark harness (tools/LocalAI.Benchmarks) with deterministic synthetic fixtures, provider-independent execution/evaluation via IChatProvider, isolated Ollama diagnostics, JSON/CSV/Markdown reports. S2.1 adds explicit exit codes/classification, residency evidence, unsupported-case handling, diagnostics hardening, resource disposal, aggregation denominators, and artifact-integrity fixes.
- S2.2: Residency observed immediately before each measured inference request; cold prep/verify per measured cold repetition; warmup success does not establish measured-run residency; unsupported cases do not trigger model load/unload/inference; performance aggregates separate observed residency states; artifact writes use atomic no-overwrite creation; partial completed run records persisted on cancellation/unexpected execution failure (exit 130 retained for user cancellation).
- S3: Provider config validation + defaults preserved; bounded configurable inference/health deadlines (defaults 180s/10s); provider-neutral error taxonomy and `AiProviderException` classification; minimal provider-neutral health/readiness contract (`IChatProvider.CheckHealthAsync`); safe disposal/idempotent disposal with in-flight cancellation and post-dispose rejection; minimal structured operational diagnostics (no prompt/response content). Benchmark harness adapted only to preserve S2 semantics with revised provider contracts.
- S3.1: Review corrections R01-R07. Exception classification/catch ordering fixed (no raw `ObjectDisposedException` leakage); admission-counted lifecycle with deferred resource disposal and deterministic `Disposed` outcomes; single-deadline health with reachability-preserving degraded states, tri-state model availability, missing-model `ModelUnavailable`, malformed-version rejection; benchmark timeout no longer sets caller-cancellation (exit 1 vs 130 preserved); diagnostics distinguish completion/length-limited/failed/error with typed `CompletionStatus`; error contracts use `AiProviderErrorCategory?` with readable string serialization; docs encoding repaired and lifecycle/health semantics documented.

## Baseline (recorded from external review; not production-qualified)
- Provider/runtime: Ollama 0.40.21, default endpoint http://127.0.0.1:11434 (loopback-only enforced for provider/diagnostics).
- Default development model: qwen2.5:7b (configurable).
- Defaults: num_ctx=4096, temperature=0.1, keep_alive=15m, concurrency=1 (instance-level), inference timeout 180s, health/discovery timeout 10s, streaming deferred.
- Target hardware: i3-1215U, 16 GB RAM, CPU inference.
- Measured (pre-S1 manual baseline, recorded): 5.1 GB model allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue observed. Keep-alive during that historical measurement was 5m (corrected record); current development default is 15m. Not production-qualified.
- S2.1 compact live benchmark (actual, 2026-12-08, local Ollama, qwen2.5:7b, warm, 1 warmup + 2 measured reps, timeout 120s, temp 0.1, ctx 4096, keep_alive 15m, suite core-quality-v1): 16 total run records (1 warmup + 15 measured). Measured-only: transport success 14/15; generation completed 12/15; task pass/fail 10/2 (eligible denominator 12); manual review required 2; unsupported 1 (streaming-ttft, not executed); unevaluated 0; infra failures 0; cancelled 0; timed out 0. Category task pass rates (eligible only): classification 1.0, constraint 0.0, extraction 1.0, inspection n/a (manual-review only), instruction 1.0, json 1.0, reliability 1.0, streaming n/a (unsupported). Observed failures: forbidden-content (2/2, model included "cloud"); inspection-summary manual review required (2/2 automated checks passed, not final semantic pass). Median successful wall ms / tok/s: classification 3168.8/4.92, constraint 5420.3/3.95, extraction 1863.8/8.38, inspection 17255.5/3.92, instruction 1412.7/4.54, json 6043.7/4.11, truncation 6135.6/4.12. **Residency evidence note:** historical/pre-S2.2 method where noted.
- S2.1 verified cold probe (actual, 2026-12-08, qwen2.5:7b, --mode cold --verify-cold --warmups 0 --repetitions 1 --case exact-echo): requested=cold; observed=verified-cold (model not listed in /api/ps after unload); load_ms=11287.1309; total 12860.3871ms; eval 1056.1688ms; 4.735 tok/s; task passed. Not a benchmark comparison. Historical/pre-S2.2 residency observation method.
- S2.1 infrastructure-failure checks (actual): unavailable endpoint (127.0.0.1:11435, 2s timeout) produced timed-out unevaluated run and exit code 1; missing model (definitely-not-installed-model) produced infrastructure failure and exit code 1; reports persisted.
- S2.2 live verification (actual, 2026-12-08, local Ollama, qwen2.5:7b, `exact-echo` only): warm 2/2 measured pass (rep1 not-loaded/load 18029.1347ms; rep2 loaded/load 35.7574ms). Cold verified evidence: 2 measured verified-cold reps (batch rep1 load 14375.8913ms; extra single rep load 10177.8635ms). Cold batch deviation: rep2 unverified ("model still listed in /api/ps after unload", load 37.3843ms) but task-pass; not counted as verified-cold evidence. Historical evidence preserved.
- S3 live verification (actual, 2026-12-08, local Ollama, qwen2.5:7b, temp harness): health/readiness reachable+model available+ready (version 0.40.21). Successful exact-echo inference completed (`Local AI operational.`, 5 completion tokens). Missing-model readiness: reachable=true, modelAvailable=false, ready=false, actionable message. Unavailable endpoint (`http://127.0.0.1:11435`): health reported unreachable/timeout; inference classified `Timeout` (transient) "Ollama inference deadline exceeded (2s)". Bounded timeout: 1ms inference deadline classified `Timeout` (transient). Caller cancellation: 1ms caller token produced `TaskCanceledException` (caller cancellation precedence preserved). No Ollama stop/unrelated-model changes; server-side cancellation not claimed without evidence.
- S3.1 live verification (actual, 2026-12-08, local Ollama, qwen2.5:7b, temp harness not committed): ready health reachable=true/modelAvailable=true/ready=true (version `0.40.21`); missing-model health reachable=true/modelAvailable=false/ready=false with `ModelUnavailable`; exact-echo completed (`Local AI operational.`, finish=stop); 1ms inference deadline classified `Timeout`; 1ms caller cancellation raised `TaskCanceledException` (caller precedence preserved). No model installs, no Ollama stop, no full benchmark rerun.

## Acceptance status
- S2.2: **Externally accepted** (R01-R05 evidence preserved; no re-verification of accepted baseline).
- S3: Implemented; external review corrections addressed in S3.1.
- S3.1: Implemented (pending external review; no self-approval). Evidence recorded in `docs/CHANGELOG.md`, `docs/TESTING.md`, and S3.1 live verification above.

## Next slice
- S4 - Reusable streaming chat (Core + provider) (NOT started; awaits authorization)

## Blockers / pending
- KI-001: .NET 10 SDK not installed system-wide; local .dotnet/ SDK workaround used (gitignored).
- KI-003: cold unload verification via `/api/ps` can report `unverified` when the model remains listed (evidence limitation).
- S3.1 remains pending external review (no self-approval); S4 not started.
