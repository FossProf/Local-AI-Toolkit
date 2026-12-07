using Xunit;

namespace LocalAI.Core.Tests;

public class ToolkitInfoTests
{
    [Fact]
    public void ProductNameIsExpected()
    {
        Assert.Equal("LocalAI Toolkit", ToolkitInfo.ProductName);
    }
}
