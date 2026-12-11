using System.Text.Json;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public sealed class OllamaStructuredOutputTests
{
    [Fact]
    public async Task StructuredRequestUsesNativeFormatAndTextRequestDoesNot()
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(new
        {
            model = "fake", message = new { role = "assistant", content = "{\"marker\":\"ok\"}" }, done = true, done_reason = "stop"
        })));
        using var provider = new OllamaChatProvider(new OllamaOptions { DefaultModel = "fake" }, handler, false);
        using var schema = JsonDocument.Parse("{\"type\":\"object\"}");

        await provider.SendStructuredChatAsync(new StructuredChatRequest
        {
            Chat = new ChatRequest { Messages = [ChatMessage.User("structured")] },
            Schema = schema.RootElement.Clone()
        });
        using var structuredPayload = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.Equal(JsonValueKind.Object, structuredPayload.RootElement.GetProperty("format").ValueKind);

        await provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("text")] });
        using var textPayload = JsonDocument.Parse(handler.LastRequestBody!);
        Assert.False(textPayload.RootElement.TryGetProperty("format", out _));
    }
}
