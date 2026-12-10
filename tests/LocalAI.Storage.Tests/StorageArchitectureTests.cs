using LocalAI.Storage;
using Xunit;

namespace LocalAI.Storage.Tests;

public class StorageArchitectureTests
{
    [Fact]
    public void StorageAssemblyDoesNotReferenceApplicationOrProviderAssemblies()
    {
        var references = typeof(SqliteConversationStore).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToArray();

        Assert.DoesNotContain("LocalAI.Chat.Wpf", references);
        Assert.DoesNotContain("LocalAI.Providers.Ollama", references);
        Assert.DoesNotContain("PresentationFramework", references);
        Assert.DoesNotContain("PresentationCore", references);
    }
}
