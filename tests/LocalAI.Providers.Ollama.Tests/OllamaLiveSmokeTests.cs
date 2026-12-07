using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaLiveSmokeTests
{
    [Fact]
    [Trait("Category", "Live")]
    public async Task LiveOllamaSmokeTest_WhenOptedIn()
    {
        if (Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") != "1")
        {
            return;
        }

        using var provider = new OllamaChatProvider(new OllamaOptions());
        var models = await provider.ListModelsAsync();
        Assert.Contains(models, m => string.Equals(m.Name, "qwen2.5:7b", StringComparison.OrdinalIgnoreCase));

        var request = new ChatRequest
        {
            Model = "qwen2.5:7b",
            Messages = [ChatMessage.User("Respond with exactly: Local AI operational.")],
            Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 64, KeepAlive = TimeSpan.FromMinutes(15) }
        };

        var response = await provider.SendChatAsync(request);

        Assert.Equal(ChatCompletionStatus.Completed, response.Status);
        Assert.Equal("qwen2.5:7b", response.Model);
        Assert.False(string.IsNullOrWhiteSpace(response.Content));

        Console.WriteLine($"LIVE_MODEL={response.Model}");
        Console.WriteLine($"LIVE_STATUS={response.Status}");
        Console.WriteLine($"LIVE_FINISH={response.FinishReason}");
        Console.WriteLine($"LIVE_PROMPT_TOKENS={response.Usage?.PromptTokenCount}");
        Console.WriteLine($"LIVE_COMPLETION_TOKENS={response.Usage?.CompletionTokenCount}");
        Console.WriteLine($"LIVE_TOTAL_MS={response.Timing?.TotalDuration?.TotalMilliseconds}");
        Console.WriteLine($"LIVE_EVAL_MS={response.Timing?.EvalDuration?.TotalMilliseconds}");
        Console.WriteLine($"LIVE_CONTENT={response.Content}");
    }

    [Fact]
    [Trait("Category", "Live")]
    public async Task LiveOllamaCancellation_WhenOptedIn()
    {
        if (Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") != "1")
        {
            return;
        }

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
