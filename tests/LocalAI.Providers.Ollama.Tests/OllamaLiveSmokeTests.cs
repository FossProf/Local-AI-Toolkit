using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaLiveSmokeTests
{
    [SkippableFact]
    [Trait("Category", "Live")]
    public async Task LiveOllamaSmokeTest_WhenOptedIn()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") == "1",
            "Set LOCALAI_RUN_LIVE_TESTS=1 and run with --filter Category=Live.");

        using var provider = new OllamaChatProvider(new OllamaOptions());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var models = await provider.ListModelsAsync(cts.Token);
        Assert.Contains(models, m => string.Equals(m.Name, "qwen2.5:7b", StringComparison.OrdinalIgnoreCase));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var request = new ChatRequest
        {
            Model = "qwen2.5:7b",
            Messages = [ChatMessage.User("Respond with exactly: Local AI operational.")],
            Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 64, KeepAlive = TimeSpan.FromMinutes(15) }
        };

        var response = await provider.SendChatAsync(request, cts.Token);
        sw.Stop();

        var content = response.Content ?? string.Empty;
        var exactMatch = string.Equals(content.Trim(), "Local AI operational.", StringComparison.Ordinal);

        Console.WriteLine($"LIVE_MODELS={string.Join(",", models.Select(m => m.Name))}");
        Console.WriteLine($"LIVE_MODEL={response.Model}");
        Console.WriteLine($"LIVE_STATUS={response.Status}");
        Console.WriteLine($"LIVE_FINISH={response.FinishReason}");
        Console.WriteLine($"LIVE_PROMPT_TOKENS={response.Usage?.PromptTokenCount}");
        Console.WriteLine($"LIVE_COMPLETION_TOKENS={response.Usage?.CompletionTokenCount}");
        Console.WriteLine($"LIVE_TOTAL_MS={response.Timing?.TotalDuration?.TotalMilliseconds}");
        Console.WriteLine($"LIVE_LOAD_MS={response.Timing?.LoadDuration?.TotalMilliseconds}");
        Console.WriteLine($"LIVE_PROMPT_EVAL_MS={response.Timing?.PromptEvalDuration?.TotalMilliseconds}");
        Console.WriteLine($"LIVE_EVAL_MS={response.Timing?.EvalDuration?.TotalMilliseconds}");
        var evalMs = response.Timing?.EvalDuration?.TotalMilliseconds;
        var completionTokens = response.Usage?.CompletionTokenCount;
        var tps = evalMs.HasValue && evalMs.Value > 0 && completionTokens.HasValue ? (completionTokens.Value / (evalMs.Value / 1000.0)) : (double?)null;
        Console.WriteLine($"LIVE_TOKENS_PER_SEC={tps}");
        Console.WriteLine($"LIVE_WALL_MS={sw.Elapsed.TotalMilliseconds}");
        Console.WriteLine($"LIVE_EXACT_MATCH={exactMatch}");
        Console.WriteLine($"LIVE_CONTENT={content}");

        Assert.Equal(ChatCompletionStatus.Completed, response.Status);
        Assert.Equal("qwen2.5:7b", response.Model);
        Assert.False(string.IsNullOrWhiteSpace(content));
    }

    [SkippableFact]
    [Trait("Category", "Live")]
    public async Task LiveOllamaCancellation_WhenOptedIn()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") == "1",
            "Set LOCALAI_RUN_LIVE_TESTS=1 and run with --filter Category=Live.");

        using var provider = new OllamaChatProvider(new OllamaOptions());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1));
        var request = new ChatRequest
        {
            Model = "qwen2.5:7b",
            Messages = [ChatMessage.User("Write a long story about a lighthouse.")],
            Options = new ChatRequestOptions { MaxOutputTokens = 256 }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.SendChatAsync(request, cts.Token));
    }
}
