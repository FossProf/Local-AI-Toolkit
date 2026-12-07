using LocalAI.Core.Abstractions;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class OllamaProviderInfoTests
{
    [Fact]
    public void ProviderNameIsExpected()
    {
        Assert.Equal("Ollama", OllamaProviderInfo.ProviderName);
    }

    [Fact]
    public void ToolkitProductUsesCore()
    {
        Assert.Equal(Core.ToolkitInfo.ProductName, OllamaProviderInfo.ToolkitProduct);
    }
}
