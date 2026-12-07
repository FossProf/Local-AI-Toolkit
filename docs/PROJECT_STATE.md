# Project State - LocalAI Toolkit

## Current slice
- **Slice:** S1.1 - External review corrections
- **Status:** Implemented (pending external review)

## S0/S0.1/S1 status
- S0/S0.1: **Externally accepted** (2026-12-07). KI-002 resolved via user-confirmed desktop verification.
- S1: Conditionally accepted; S1.1 corrections applied.

## Implementation status
- S0: Solution structure, build config, minimal WPF shells, governance docs.
- S1: Provider-independent Core contracts + Ollama provider (non-streaming) + mocked tests + opt-in live smoke.
- S1.1: Transport hardening (loopback-only, no redirect, no proxy, endpoint validation; handler injection restricted to internal test seam), configurable instance-level concurrency gate (default 1), option precedence fix (request > provider defaults > toolkit baseline), model-inventory/error-handling hardening, reasoning-content preservation, live-test accounting fix (SkippableFact), docs/usage corrections.

## Baseline (recorded from external review; not production-qualified)
- Provider/runtime: Ollama `0.40.21`, default endpoint `http://127.0.0.1:11434` (configurable; S1/S1.1 enforce loopback only).
- Default development model: `qwen2.5:7b` (configurable).
- Defaults: `num_ctx=4096`, `temperature=0.1`, `keep_alive=15m`, concurrency=1 (instance-level), streaming when implemented (non-streaming now).
- Target hardware: i3-1215U, 16 GB RAM, CPU inference.
- Measured (pre-S1 manual baseline, recorded): 5.1 GB model allocation; cold 49.33s / 3.27 tok/s; warm 14.40s / 5.92 tok/s; 84 tokens; natural stop; identical output; minor factual fidelity issue observed. Keep-alive during that historical measurement was 5m (corrected record); current development default is 15m. Not production-qualified.
- S1.1 live smoke (opt-in, 2026-12-07, local Ollama, `qwen2.5:7b`): models discovered included `qwen2.5:7b` (also `gemma3:1b` present). Prompt: "Respond with exactly: Local AI operational." Result content=`Local AI operational.` (exact-match=true); status=Completed; finish=stop; prompt_tokens=37; completion_tokens=5; total_ms=1250.3294; load_ms= (not reported by provider in this run); prompt_eval_ms= (not reported); eval_ms=1040.53; tokens/sec=4.805 (completion/eval). A separate run showed higher total/load (cold-ish) 22017ms/20568ms; warm run 1250ms. Cancellation live test: passed (OperationCanceledException on 1ms CTS). Not a benchmark.
- S2 retains automated benchmarking; further manual model selection deferred.

## Acceptance status (S1.1)
- S1-R01 transport hardening: **met (verified by tests/code)**
- S1-R02 concurrency default/enforcement: **met (verified by tests)**
- S1-R03 option precedence: **met (verified by tests)**
- S1-R04 live test accounting: **met** (live tests now SkippableFact; default filtered run excludes them; opt-in run executed)
- S1-R05 live verification: **met (executed, actual metrics recorded)**
- S1-R06/R07 response/error handling: **met (verified by tests)**
- S1-R08 reasoning preservation: **met (verified by tests)**
- Debug/Release builds successful: **met (verified)**
- Unit tests passing: **met (verified)**
- S1.1 marked implemented/pending external review: **met**

## Next slice
- S2 - Automated hardware/model benchmarks (NOT started; awaits authorization)

## Blockers / pending
- KI-001: .NET 10 SDK not installed system-wide; local `.dotnet/` SDK workaround used (gitignored).
