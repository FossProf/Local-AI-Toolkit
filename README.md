# LocalAI Toolkit

Reusable, local-first AI toolkit for .NET/WPF applications.

## Purpose
- Provide provider-independent core abstractions for local LLM access.
- Provide an embeddable WPF chat control (future slices).
- Provide a standalone assistant host and an independent sample host.

## Prerequisites
- Windows 11 (target platform)
- .NET 10 SDK (pinned via `global.json`; `10.0.100` with `latestFeature` roll-forward)
- For WPF build/run: Windows desktop targeting pack (included with .NET SDK on Windows)
- Ollama for live provider use/tests. Baseline: Ollama `0.40.21`, default endpoint `http://127.0.0.1:11434`, default development model `qwen2.5:7b` (configurable).

## Build
```powershell
# From repo root. Use .\.dotnet\dotnet.exe if a local SDK was installed (see docs/KNOWN_ISSUES.md).
dotnet --info
dotnet restore LocalAI.Toolkit.sln
dotnet build LocalAI.Toolkit.sln -c Debug --no-restore
dotnet build LocalAI.Toolkit.sln -c Release --no-restore
```

## Test
```powershell
dotnet test LocalAI.Toolkit.sln -c Release --no-build --filter "Category!=Live"
```

Opt-in live Ollama smoke test (requires running local Ollama + installed `qwen2.5:7b`):
```powershell
$env:LOCALAI_RUN_LIVE_TESTS = "1"
dotnet test tests/LocalAI.Providers.Ollama.Tests/LocalAI.Providers.Ollama.Tests.csproj -c Release --no-build --filter "Category=Live" --logger "console;verbosity=detailed"
Remove-Item Env:\LOCALAI_RUN_LIVE_TESTS
```

## Run
```powershell
dotnet run --project src/LocalAI.Standalone/LocalAI.Standalone.csproj
dotnet run --project src/LocalAI.SampleHost/LocalAI.SampleHost.csproj
```

## S1 headless usage (Ollama)
```csharp
using LocalAI.Core.Models;
using LocalAI.Providers.Ollama;

using var provider = new OllamaChatProvider(new OllamaOptions
{
    Endpoint = new Uri("http://127.0.0.1:11434"), // loopback only in S1/S1.1
    DefaultModel = "qwen2.5:7b",
    MaxConcurrency = 1 // per-provider-instance gate
});

var response = await provider.SendChatAsync(new ChatRequest
{
    Messages = [ChatMessage.User("Respond with exactly: Local AI operational.")],
    Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 64 }
});

Console.WriteLine(response.Status);   // Completed / LengthLimited / Failed
Console.WriteLine(response.Content);
Console.WriteLine(response.ReasoningContent); // optional; null when not provided
```

Option precedence: request options override provider defaults; provider defaults override toolkit baseline. Concurrency is enforced per provider instance (default 1); shared runtime-wide scheduling is deferred.

## S4 headless streaming + conversation
```csharp
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Providers.Ollama;

using var provider = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" });
var conversation = new ChatConversation(provider, new ConversationOptions
{
    Model = "qwen2.5:7b",
    SystemInstruction = "You are terse.",
    Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 64 }
});

await foreach (var update in conversation.StreamAsync("Reply with exactly: Local AI operational."))
{
    if (update is ConversationDelta delta && delta.Content is not null)
    {
        Console.Write(delta.Content); // incremental content; delta.Reasoning is separate and optional
    }
    else if (update is ConversationTurnCompleted completed)
    {
        var result = completed.Result; // Outcome, metrics, usage, timing, committed message
        Console.WriteLine($"\n{result.Outcome}");
    }
}
```
Streaming uses `IStreamingChatProvider` (`IAsyncEnumerable`); non-streaming `IChatProvider` is unchanged. Provider streams hold the per-instance admission gate until enumeration ends or is disposed; method and enumerator cancellation tokens combine. Conversation history commits the user message at submission start and the assistant message only on completed generation after provider cleanup and a version/cancellation commit check; `Reset()` clears history, `Cancel()` cancels only the active turn without clearing history, and late resets/cancels invalidate completion. Overlapping submissions throw `InvalidOperationException`. Client metrics include total elapsed and time-to-first content/reasoning (fragment-level, not token-level). WPF chat UI and persistence remain future slices.

## S2 benchmark harness (CLI)

`tools/LocalAI.Benchmarks` runs a repeatable, provider-independent benchmark harness (Ollama default provider) with deterministic synthetic fixtures.

```powershell
# options
.\.dotnet\dotnet.exe run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- --help

# compact warm benchmark (2 measured reps, 1 warmup) against installed qwen2.5:7b
.\.dotnet\dotnet.exe run --project tools/LocalAI.Benchmarks/LocalAI.Benchmarks.csproj -- --model qwen2.5:7b --mode warm --warmups 1 --repetitions 2 --timeout-seconds 180 --output-dir BenchmarkResults
```

Outputs (gitignored): JSON (raw responses + full run records), CSV, and Markdown summary in `BenchmarkResults/` (filenames include UTC timestamp + run ID). Cold runs are explicit opt-in (`--mode cold|both`, optional `--verify-cold`) and may unload the selected model. Deterministic checks do not establish complete semantic correctness; manual-review cases are reported separately.

Exit codes: `0` benchmark executed (including model-quality failures), `1` infrastructure/execution failure, `2` invalid configuration, `130` user cancellation. Results are persisted before failure exit where practical.

S2.2 integrity notes: residency is observed immediately before each measured inference request; cold prep/verify runs per measured cold repetition; warmup success does not establish measured-run residency; unsupported cases do not trigger model load/unload/inference; performance aggregates separate observed residency states; artifact writes use atomic no-overwrite creation.

S3 notes: provider config is validated before execution; inference/health deadlines are bounded (defaults 180s/10s) and include queue wait; provider errors are classified (timeout/cancelled/disposed/unavailable/model-unavailable/etc.) with readable string serialization; health checks do not load models and report tri-state model availability plus reachability-preserving degraded states; disposal is admission-aware, deferred, and idempotent; chat diagnostics distinguish completion/length-limited/failed/error.

## Documentation
- [Handoff](docs/HANDOFF.md)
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
S0-S3.1 externally accepted baseline (S2.x benchmark evidence preserved). S4 conditionally accepted; S4.1 streaming/conversation integrity corrections implemented (pending external review): provider-independent `IAsyncEnumerable` streaming, admission lifecycle, deterministic commit/cancellation semantics, and conversation history/metrics. No functional chat UI, persistence, profiles, agents/tools, or production qualification yet.
