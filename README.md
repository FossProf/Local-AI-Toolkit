# LocalAI Toolkit

Reusable, local-first AI toolkit for .NET/WPF applications.

## Purpose
- Provide provider-independent core abstractions for local LLM access.
- Provide an embeddable WPF chat control with streaming, cancellation, profiles, and persistence.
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

Both hosts use loopback Ollama and `qwen2.5:7b` by default. The control reports provider/model readiness, streams responses, supports cancellation and reset, and restores the most recent persistent conversation. For a manual check, send an exact-response prompt, cancel a longer prompt, retry, then close and reopen the host.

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
Streaming uses `IStreamingChatProvider` (`IAsyncEnumerable`); non-streaming `IChatProvider` is unchanged. The reusable `LocalAI.Chat.Wpf.ChatControl` is MVVM-based and host-composed: it displays history, streams assistant content, separates reasoning, supports cancellation/recovery/profile selection, and restores persistent conversations. Standalone and SampleHost use SQLite and Ollama at the host boundary. The development host supplies `qwen2.5:7b`, temperature 0.1, context 4096, keep-alive 15m, and an explicit 2048-token output default.

S9.1 host context integrity is implemented and pending external review. Context payloads are transient, rendered with deterministic structured boundaries and bounded character budgets, and request-scoped WPF context is forwarded under shared operation ownership; derived assistant responses remain ordinary persisted history.

## S5 local SQLite persistence
```csharp
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

using var provider = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" });
using var store = new SqliteConversationStore(new SqliteConversationStoreOptions
{
    // Optional; default is %LOCALAPPDATA%\LocalAI Toolkit\conversations.db
    DatabasePath = @"C:\temp\localai-conversations.db"
});

var conversation = await ChatConversation.CreateAsync(provider, store, new CreateConversationRequest
{
    Title = "Work notes",
    Model = "qwen2.5:7b",
    SystemInstruction = "Be concise.",
    RequestOptions = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096 }
});

var result = await conversation.SendAsync("Summarize the latest entry.");
var conversationId = conversation.ConversationId;
conversation.Dispose();

// Later/after restart: restore ordered committed history.
using var restored = await ChatConversation.RestoreAsync(provider, store, conversationId!.Value);
Console.WriteLine(restored.Title);
Console.WriteLine(restored.History.Count);
```

Persistence is local-only SQLite (EF Core 10.0.16; migrations applied by `InitializeAsync`). User input is persisted before inference; assistant content is added to restored history only after successful finalization (`PersistenceFailed` otherwise). Failed/cancelled turns keep evidence but no committed assistant message. Unfinished turns are recovered as `Interrupted`. Persistent conversations use `ResetAsync()` (sync `Reset()` is rejected); `Cancel()` remains available. The database is not encrypted at rest by this slice, is not synchronized externally, and database/WAL/SHM files are gitignored. No automatic replay is performed.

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

S3 notes: provider config is validated before execution; inference/health deadlines are bounded (defaults 600s/10s) and include queue wait; provider errors are classified (timeout/cancelled/disposed/unavailable/model-unavailable/etc.) with readable string serialization; health checks do not load models and report tri-state model availability plus reachability-preserving degraded states; disposal is admission-aware, deferred, and idempotent; chat diagnostics distinguish completion/length-limited/failed/error.

S8 Standalone: the built application provides a conversation sidebar with search/open/new/rename/delete, profile CRUD and versioned JSON import/export, validated local Ollama settings, and the reusable streaming chat surface. Provider settings are stored under the local application-data directory and require restart to rebuild the provider.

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
- [Independent host integration](docs/INTEGRATION.md)

## Status
S0-S8.6.1 externally accepted baseline (S2.x benchmark evidence preserved). Local SQLite persistence, profiles, WPF chat, and standalone management are accepted slices; encryption at rest, remote synchronization, and production qualification remain out of scope.
S8.4/S8.5/S8.6.1 status: externally accepted. Standalone and embedded ChatViewModel share one lease-based operation coordinator; replacement publication, active identity, profile snapshots, settings validation, and shutdown are coordinated at the host boundary. Evidence is recorded in `docs/TESTING.md`.
S9/S9.1 status: provider-neutral host context injection is externally accepted. Hosts can assign, replace, remove, or clear conversation context, or supply one-request context through immutable bounded snapshots. Context is rendered as untrusted reference data and excluded from persistent history/restoration.
S0-S12.3 are externally accepted. S13 is implemented and pending external review. `LocalAI.SampleHost` demonstrates independent host composition of embedded chat, headless text/structured execution, profiles, synthetic context, and separate persisted project conversations. `LocalAI.Core.Tools` adds metadata-only provider-neutral tool contracts and host-owned registries; tool execution and authorization remain future scope. It is a functional demonstration, not a production inspection integration.
# S12.3 host integration note

`LocalAI.SampleHost` demonstrates independent host composition using the existing Core, provider, storage, operation-coordination, chat, and headless contracts. It uses a dedicated SampleHost database and stable project identity index; current synthetic observations are transient, untrusted conversation context and are refreshed under the host's shared operation lease. Review proposals are revision-bound and cannot be accepted after source edits, cancellation, failure, or shutdown.
