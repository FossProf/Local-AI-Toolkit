using System.Net;
using System.Text;
using System.Text.Json;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaChatProviderTests
{
    [Fact]
    public async Task SendChatAsync_SerializesRequestWithOrderedMessagesAndOptions()
    {
        var handler = new StubHttpMessageHandler((req, ct) =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("http://127.0.0.1:11434/api/chat", req.RequestUri!.ToString());
            return Task.FromResult(StubHttpMessageHandler.JsonResponse(new
            {
                model = "qwen2.5:7b",
                message = new { role = "assistant", content = "ok" },
                done = true,
                done_reason = "stop",
                prompt_eval_count = 10,
                eval_count = 2,
                total_duration = 1000000L,
                load_duration = 100L,
                prompt_eval_duration = 200L,
                eval_duration = 300L
            }));
        });

        using var provider = new OllamaChatProvider(new OllamaOptions
        {
            Endpoint = new Uri("http://127.0.0.1:11434"),
            DefaultModel = "qwen2.5:7b",
            Defaults = new OllamaOptions.ChatRequestDefaults { Temperature = 0.1, ContextWindow = 4096, KeepAlive = TimeSpan.FromMinutes(15) }
        }, handler);

        var request = new ChatRequest
        {
            Model = "qwen2.5:7b",
            Messages =
            [
                ChatMessage.System("system first"),
                ChatMessage.User("user second"),
                ChatMessage.Assistant("assistant third")
            ],
            Options = new ChatRequestOptions
            {
                Temperature = 0.2,
                ContextWindow = 2048,
                MaxOutputTokens = 128,
                KeepAlive = TimeSpan.FromMinutes(10)
            }
        };

        var response = await provider.SendChatAsync(request);

        Assert.NotNull(handler.LastRequestBody);
        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        var root = doc.RootElement;
        Assert.Equal("qwen2.5:7b", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("10m", root.GetProperty("keep_alive").GetString());

        var messages = root.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("system first", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("user second", messages[1].GetProperty("content").GetString());
        Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
        Assert.Equal("assistant third", messages[2].GetProperty("content").GetString());

        var options = root.GetProperty("options");
        Assert.Equal(0.2, options.GetProperty("temperature").GetDouble(), 3);
        Assert.Equal(2048, options.GetProperty("num_ctx").GetInt32());
        Assert.Equal(128, options.GetProperty("num_predict").GetInt32());

        Assert.Equal(ChatCompletionStatus.Completed, response.Status);
        Assert.True(response.IsSuccess);
        Assert.Equal("ok", response.Content);
    }

    [Fact]
    public async Task SendChatAsync_UsesConfiguredDefaultsWhenRequestOmitsOptions()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
        {
            model = "mymodel",
            message = new { role = "assistant", content = "ok" },
            done = true,
            done_reason = "stop"
        })));

        using var provider = new OllamaChatProvider(new OllamaOptions
        {
            Endpoint = new Uri("http://localhost:11434"),
            DefaultModel = "mymodel",
            Defaults = new OllamaOptions.ChatRequestDefaults { Temperature = 0.1, ContextWindow = 4096, KeepAlive = TimeSpan.FromMinutes(15) }
        }, handler);

        await provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });

        using var doc = JsonDocument.Parse(handler.LastRequestBody!);
        var root = doc.RootElement;
        Assert.Equal("mymodel", root.GetProperty("model").GetString());
        Assert.Equal("15m", root.GetProperty("keep_alive").GetString());
        Assert.Equal(0.1, root.GetProperty("options").GetProperty("temperature").GetDouble(), 3);
        Assert.Equal(4096, root.GetProperty("options").GetProperty("num_ctx").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("options").GetProperty("num_predict").ValueKind);
    }

    [Fact]
    public async Task SendChatAsync_MapsSuccessAndMetrics()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
        {
            model = "qwen2.5:7b",
            message = new { role = "assistant", content = "Local AI operational." },
            done = true,
            done_reason = "stop",
            prompt_eval_count = 20,
            eval_count = 5,
            total_duration = 1500000000L,
            load_duration = 100000000L,
            prompt_eval_duration = 200000000L,
            eval_duration = 300000000L
        })));

        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);
        var result = await provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });

        Assert.Equal("Local AI operational.", result.Content);
        Assert.Equal("qwen2.5:7b", result.Model);
        Assert.Equal(ChatCompletionStatus.Completed, result.Status);
        Assert.Equal("stop", result.FinishReason);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Usage);
        Assert.Equal(20, result.Usage!.PromptTokenCount);
        Assert.Equal(5, result.Usage.CompletionTokenCount);
        Assert.Equal(25, result.Usage.TotalTokenCount);
        Assert.NotNull(result.Timing);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), result.Timing!.TotalDuration);
        Assert.Equal(TimeSpan.FromMilliseconds(100), result.Timing.LoadDuration);
        Assert.Equal(TimeSpan.FromMilliseconds(200), result.Timing.PromptEvalDuration);
        Assert.Equal(TimeSpan.FromMilliseconds(300), result.Timing.EvalDuration);
    }

    [Fact]
    public async Task SendChatAsync_MapsLengthTruncationAsNotSuccess()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
        {
            model = "qwen2.5:7b",
            message = new { role = "assistant", content = "partial" },
            done = true,
            done_reason = "length"
        })));

        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);
        var result = await provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] });

        Assert.Equal(ChatCompletionStatus.LengthLimited, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Equal("length", result.FinishReason);
        Assert.Equal("partial", result.Content);
    }

    [Fact]
    public async Task ListModelsAsync_ParsesTags()
    {
        var handler = new StubHttpMessageHandler((req, ct) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("http://127.0.0.1:11434/api/tags", req.RequestUri!.ToString());
            return Task.FromResult(StubHttpMessageHandler.JsonResponse(new
            {
                models = new[]
                {
                    new { name = "qwen2.5:7b" },
                    new { name = "llama3:8b" }
                }
            }));
        });

        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);
        var models = await provider.ListModelsAsync();

        Assert.Equal(2, models.Count);
        Assert.Contains(models, m => m.Name == "qwen2.5:7b");
        Assert.Contains(models, m => m.Name == "llama3:8b");
    }

    [Fact]
    public async Task IsModelAvailableAsync_ReturnsExpectedValue()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
        {
            models = new[] { new { name = "qwen2.5:7b" } }
        })));

        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);
        Assert.True(await provider.IsModelAvailableAsync("qwen2.5:7b"));
        Assert.False(await provider.IsModelAvailableAsync("missing:model"));
    }

    [Fact]
    public async Task SendChatAsync_ThrowsOnHttpError()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { error = "boom" }, HttpStatusCode.InternalServerError)));
        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task SendChatAsync_ThrowsOnConnectionFailure()
    {
        var handler = new StubHttpMessageHandler((req, ct) => throw new HttpRequestException("nope"));
        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
        Assert.Contains("Failed to connect", ex.Message);
    }

    [Fact]
    public async Task SendChatAsync_ThrowsOnMalformedJson()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not json", Encoding.UTF8, "application/json")
        }));
        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);

        await Assert.ThrowsAsync<AiProviderException>(() => provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
    }

    [Fact]
    public async Task SendChatAsync_ThrowsOnIncompleteResponse()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
        {
            model = "qwen2.5:7b",
            message = new { role = "assistant", content = "partial" },
            done = false
        })));
        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
        Assert.Contains("incomplete", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendChatAsync_ThrowsOnMissingModel()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { error = "model not found" }, HttpStatusCode.NotFound)));
        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);

        var ex = await Assert.ThrowsAsync<AiProviderException>(() => provider.SendChatAsync(new ChatRequest { Model = "nope:latest", Messages = [ChatMessage.User("hi")] }));
        Assert.Contains("nope:latest", ex.Message);
    }

    [Fact]
    public async Task SendChatAsync_PropagatesCancellation()
    {
        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            return StubHttpMessageHandler.JsonResponse(new { });
        });
        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }, cts.Token));
    }

    [Fact]
    public void Constructor_RejectsNonLoopbackEndpoint()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        var ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { Endpoint = new Uri("http://example.com:11434") }, handler));
        Assert.Contains("loopback", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Constructor_RejectsRemoteHttpsEndpoint()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new { })));
        var ex = Assert.Throws<AiProviderException>(() => new OllamaChatProvider(new OllamaOptions { Endpoint = new Uri("https://remote.example/") }, handler));
        Assert.Contains("loopback", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
