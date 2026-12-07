using System.Net;
using System.Text.Json;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaChatProviderRedirectTests
{
    [Fact]
    public async Task SendChatAsync_RejectsRedirectResponses()
    {
        var handler = new StubHttpMessageHandler((req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("http://example.com/other") }
        }));

        using var provider = new OllamaChatProvider(new OllamaOptions(), handler);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => provider.SendChatAsync(new ChatRequest { Messages = [ChatMessage.User("hi")] }));
        Assert.Contains("redirect", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
