using System.Reflection;
using LocalAI.Core.Abstractions;
using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class ArchitectureDependencyTests
{
    [Fact]
    public void OllamaAssemblyReferencesCore()
    {
        Assert.Equal("LocalAI Toolkit", OllamaProviderInfo.ToolkitProduct);
        var references = typeof(OllamaChatProvider).Assembly.GetReferencedAssemblies();
        Assert.Contains(references, a => a.Name == "LocalAI.Core");
    }

    [Fact]
    public void OllamaAssemblyDoesNotReferenceWpfOrHosts()
    {
        var references = typeof(OllamaChatProvider).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, a => a.Name == "LocalAI.Chat.Wpf");
        Assert.DoesNotContain(references, a => a.Name == "LocalAI.Standalone");
        Assert.DoesNotContain(references, a => a.Name == "LocalAI.SampleHost");
    }

    [Fact]
    public void CoreProviderContractHasNoOllamaTypes()
    {
        var methods = typeof(IChatProvider).GetMethods();
        Assert.NotEmpty(methods);
        foreach (var m in methods)
        {
            Assert.DoesNotContain("Ollama", m.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
