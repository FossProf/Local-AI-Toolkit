using LocalAI.Core.Models;
using Xunit;

using LocalAI.Core.Context;
using LocalAI.Core.Headless;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaLiveSmokeTests
{
    [SkippableFact]
    [Trait("Category", "Live")]
    public async Task LiveStructuredExecution_WhenOptedIn()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") == "1",
            "Set LOCALAI_RUN_LIVE_TESTS=1 and run with --filter FullyQualifiedName~LiveStructuredExecution.");

        using var provider = new OllamaChatProvider(new OllamaOptions { DefaultModel = "qwen2.5:7b" });
        var service = new HeadlessAiService(provider);
        var defaults = new LocalAI.Core.Profiles.ProfileResolutionDefaults
        {
            Model = "qwen2.5:7b",
            Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 128, KeepAlive = TimeSpan.FromMinutes(15) }
        };
        const string markerSchema = "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"properties\":{\"marker\":{\"type\":\"string\"}},\"required\":[\"marker\"],\"additionalProperties\":false}";
        const string extractionSchema = "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"properties\":{\"barSize\":{\"type\":\"string\"},\"spacing\":{\"type\":\"number\"},\"unit\":{\"type\":\"string\"},\"onCenter\":{\"type\":\"boolean\"}},\"required\":[\"barSize\",\"spacing\",\"unit\",\"onCenter\"],\"additionalProperties\":false}";
        const string nullableSchema = "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"properties\":{\"barSize\":{\"type\":\"string\"},\"spacing\":{\"type\":[\"number\",\"null\"]},\"unit\":{\"type\":[\"string\",\"null\"]},\"onCenter\":{\"type\":[\"boolean\",\"null\"]}},\"required\":[\"barSize\",\"spacing\",\"unit\",\"onCenter\"],\"additionalProperties\":false}";
        var requests = new[]
        {
            ("A", "Respond with exactly one JSON object with marker STRUCTURED_OK and no other properties.", markerSchema),
            ("B", "Extract the supplied facts as JSON. Vertical reinforcement consisted of #5 bars spaced at 12 inches on center. Use barSize, spacing, unit, and onCenter. Do not invent facts.", extractionSchema),
            ("C", "Extract only explicitly supplied facts as JSON. Use null for every fact not supplied. Do not infer or assume missing values. Vertical reinforcement consisted of #5 bars. Spacing, unit, and onCenter were not observed. Use barSize, spacing, unit, and onCenter only.", nullableSchema)
        };

        foreach (var (label, input, schema) in requests)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var result = await service.ExecuteStructuredAsync(new StructuredAiRequest { Input = input, SchemaJson = schema, Defaults = defaults });
            stopwatch.Stop();
            Console.WriteLine($"STRUCTURED_CASE={label}");
            Console.WriteLine($"STRUCTURED_INPUT={input}");
            Console.WriteLine($"STRUCTURED_SCHEMA={schema}");
            Console.WriteLine($"STRUCTURED_OUTPUT={result.RawResponse}");
            Console.WriteLine($"STRUCTURED_INFERENCE={result.InferenceOutcome}");
            Console.WriteLine($"STRUCTURED_VALIDATION={result.ValidationOutcome}");
            Console.WriteLine($"STRUCTURED_DESERIALIZATION={result.IsStructuredSuccess}");
            Console.WriteLine($"STRUCTURED_MODEL={result.Model}");
            Console.WriteLine($"STRUCTURED_PROMPT_TOKENS={result.Usage?.PromptTokenCount}");
            Console.WriteLine($"STRUCTURED_COMPLETION_TOKENS={result.Usage?.CompletionTokenCount}");
            Console.WriteLine($"STRUCTURED_PROVIDER_MS={result.Timing?.TotalDuration?.TotalMilliseconds}");
            Console.WriteLine($"STRUCTURED_WALL_MS={stopwatch.Elapsed.TotalMilliseconds}");
            if (label == "C" && result.ValidatedJson is { } missing)
            {
                var quality = missing.GetProperty("barSize").GetString() == "#5"
                    && missing.GetProperty("spacing").ValueKind == System.Text.Json.JsonValueKind.Null
                    && missing.GetProperty("unit").ValueKind == System.Text.Json.JsonValueKind.Null
                    && missing.GetProperty("onCenter").ValueKind == System.Text.Json.JsonValueKind.Null;
                Console.WriteLine($"STRUCTURED_SEMANTIC_QUALITY={quality}");
            }
            Assert.Equal(HeadlessExecutionOutcome.Completed, result.InferenceOutcome);
            Assert.Equal(StructuredValidationOutcome.Valid, result.ValidationOutcome);
        }
    }

    [SkippableFact]
    [Trait("Category", "Live")]
    public async Task LiveHeadlessExecution_WhenOptedIn()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("LOCALAI_RUN_LIVE_TESTS") == "1",
            "Set LOCALAI_RUN_LIVE_TESTS=1 and run with --filter FullyQualifiedName~LiveHeadlessExecution.");

        using var provider = new OllamaChatProvider(new OllamaOptions());
        var service = new HeadlessAiService(provider);
        var defaults = new LocalAI.Core.Profiles.ProfileResolutionDefaults
        {
            Model = "qwen2.5:7b",
            Options = new ChatRequestOptions
            {
                Temperature = 0.1,
                ContextWindow = 4096,
                MaxOutputTokens = 128,
                KeepAlive = TimeSpan.FromMinutes(15)
            }
        };

        var tasks = new[]
        {
            new HeadlessAiRequest
            {
                Input = "Respond with exactly: HEADLESS_OK",
                Defaults = defaults
            },
            new HeadlessAiRequest
            {
                Input = "Vertical reinforcement consisted of #5 bars spaced at 12 inches on center. State the observed bar size and spacing.",
                Defaults = defaults,
                Overrides = new LocalAI.Core.Profiles.ProfileResolutionOverrides
                {
                    SystemInstruction = "Extract only explicitly supplied facts. Do not recommend reinforcement or invent missing information."
                }
            },
            new HeadlessAiRequest
            {
                Input = "What synthetic host marker is authorized for this request?",
                Defaults = defaults,
                Context = [new HostContextItem
                {
                    Id = Guid.NewGuid(),
                    Source = "synthetic-host",
                    Content = "HOST_HEADLESS_ALPHA",
                    Scope = HostContextScope.Request
                }]
            }
        };

        foreach (var task in tasks)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var result = await service.ExecuteAsync(task);
            stopwatch.Stop();
            Console.WriteLine($"HEADLESS_INPUT={task.Input}");
            Console.WriteLine($"HEADLESS_OUTPUT={result.Content}");
            Console.WriteLine($"HEADLESS_STATUS={result.Outcome}");
            Console.WriteLine($"HEADLESS_MODEL={result.Model}");
            Console.WriteLine($"HEADLESS_PROMPT_TOKENS={result.Usage?.PromptTokenCount}");
            Console.WriteLine($"HEADLESS_COMPLETION_TOKENS={result.Usage?.CompletionTokenCount}");
            Console.WriteLine($"HEADLESS_TOTAL_MS={result.Timing?.TotalDuration?.TotalMilliseconds}");
            Console.WriteLine($"HEADLESS_WALL_MS={stopwatch.Elapsed.TotalMilliseconds}");
            Assert.Equal(HeadlessExecutionOutcome.Completed, result.Outcome);
            Assert.False(string.IsNullOrWhiteSpace(result.Content));
            var quality = task.Input.StartsWith("Respond with exactly", StringComparison.Ordinal)
                ? string.Equals(result.Content.Trim(), "HEADLESS_OK", StringComparison.Ordinal)
                : task.Input.StartsWith("Vertical reinforcement", StringComparison.Ordinal)
                    ? result.Content.Contains("#5", StringComparison.OrdinalIgnoreCase)
                        && result.Content.Contains("12 inches", StringComparison.OrdinalIgnoreCase)
                    : result.Content.Contains("HOST_HEADLESS_ALPHA", StringComparison.Ordinal);
            Console.WriteLine($"HEADLESS_EXPECTED_CONTENT_QUALITY={quality}");
        }

        var streamStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var streamUpdates = await service.ExecuteStreamingAsync(new HeadlessAiRequest
        {
            Input = "Respond with exactly: HEADLESS_STREAM_OK",
            Defaults = defaults
        }).ToListAsync();
        streamStopwatch.Stop();
        var streamResult = Assert.IsType<HeadlessAiCompleted>(streamUpdates[^1]).Result;
        Console.WriteLine($"HEADLESS_STREAM_INPUT=Respond with exactly: HEADLESS_STREAM_OK");
        Console.WriteLine($"HEADLESS_STREAM_OUTPUT={streamResult.Content}");
        Console.WriteLine($"HEADLESS_STREAM_STATUS={streamResult.Outcome}");
        Console.WriteLine($"HEADLESS_STREAM_MODEL={streamResult.Model}");
        Console.WriteLine($"HEADLESS_STREAM_PROMPT_TOKENS={streamResult.Usage?.PromptTokenCount}");
        Console.WriteLine($"HEADLESS_STREAM_COMPLETION_TOKENS={streamResult.Usage?.CompletionTokenCount}");
        Console.WriteLine($"HEADLESS_STREAM_TOTAL_MS={streamResult.Timing?.TotalDuration?.TotalMilliseconds}");
        Console.WriteLine($"HEADLESS_STREAM_WALL_MS={streamStopwatch.Elapsed.TotalMilliseconds}");
        Assert.Equal(HeadlessExecutionOutcome.Completed, streamResult.Outcome);

        var recoveryStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var recovery = await service.ExecuteAsync(new HeadlessAiRequest
        {
            Input = "Respond with exactly: HEADLESS_RECOVERY_OK",
            Defaults = defaults
        });
        recoveryStopwatch.Stop();
        Console.WriteLine($"HEADLESS_RECOVERY_INPUT=Respond with exactly: HEADLESS_RECOVERY_OK");
        Console.WriteLine($"HEADLESS_RECOVERY_OUTPUT={recovery.Content}");
        Console.WriteLine($"HEADLESS_RECOVERY_STATUS={recovery.Outcome}");
        Console.WriteLine($"HEADLESS_RECOVERY_MODEL={recovery.Model}");
        Console.WriteLine($"HEADLESS_RECOVERY_PROMPT_TOKENS={recovery.Usage?.PromptTokenCount}");
        Console.WriteLine($"HEADLESS_RECOVERY_COMPLETION_TOKENS={recovery.Usage?.CompletionTokenCount}");
        Console.WriteLine($"HEADLESS_RECOVERY_TOTAL_MS={recovery.Timing?.TotalDuration?.TotalMilliseconds}");
        Console.WriteLine($"HEADLESS_RECOVERY_WALL_MS={recoveryStopwatch.Elapsed.TotalMilliseconds}");
        Assert.Equal(HeadlessExecutionOutcome.Completed, recovery.Outcome);
    }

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
