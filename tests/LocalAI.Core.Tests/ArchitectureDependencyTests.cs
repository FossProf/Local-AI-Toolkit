using System.Reflection;
using Xunit;

namespace LocalAI.Core.Tests;

public class ArchitectureDependencyTests
{
    [Fact]
    public void CoreAssemblyDoesNotReferenceOtherSolutionProjects()
    {
        var references = typeof(ToolkitInfo).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, a => a.Name != null && a.Name.StartsWith("LocalAI.", StringComparison.Ordinal));
    }
}
