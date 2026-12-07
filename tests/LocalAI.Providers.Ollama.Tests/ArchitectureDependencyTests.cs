using Xunit;

namespace LocalAI.Providers.Ollama.Tests;

public class ArchitectureDependencyTests
{
    [Fact]
    public void OllamaAssemblyReferencesCore()
    {
        // Compile-time project reference + runtime type usage proves the boundary.
        Assert.Equal("LocalAI Toolkit", OllamaProviderInfo.ToolkitProduct);
    }

    [Fact]
    public void OllamaAssemblyDoesNotReferenceWpfOrHosts()
    {
        var references = typeof(OllamaProviderInfo).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, a => a.Name == "LocalAI.Chat.Wpf");
        Assert.DoesNotContain(references, a => a.Name == "LocalAI.Standalone");
        Assert.DoesNotContain(references, a => a.Name == "LocalAI.SampleHost");
    }
}
