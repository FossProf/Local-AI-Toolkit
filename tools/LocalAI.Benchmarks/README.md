# LocalAI.Benchmarks

CLI benchmark harness for repeatable local model quality/performance/reliability checks.

## Scope (S2)
- Provider-independent execution/evaluation via `IChatProvider`.
- Ollama-specific diagnostics isolated to `Diagnostics/OllamaDiagnostics`.
- Synthetic fixtures only (no proprietary data). No AI-as-judge.

## Run
From repo root:

```powershell
# list options
.\.dotnet\dotnet.exe run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- --help

# compact warm benchmark (default suite/model)
.\.dotnet\dotnet.exe run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- --model qwen2.5:7b --mode warm --warmups 1 --repetitions 2 --output-dir BenchmarkResults
```

## Cold mode
Cold mode is explicit opt-in (`--mode cold` or `--mode both`). It requests model unload via Ollama (`keep_alive=0`) and may affect other local consumers. Use `--verify-cold` to record best-effort verification via `/api/ps`; if unverifiable, result is marked `unverified`.

## Outputs
Writes JSON (full run records + raw responses), CSV (flat summaries), and a Markdown summary to the output directory. `BenchmarkResults/` is gitignored.

## Scoring limits
Deterministic checks cover transport/completion and rule-based task validation (exact/normalized match, contains/regex, JSON structure/values). They do **not** establish complete semantic correctness. Manual-review cases are reported separately and raw outputs are preserved.
