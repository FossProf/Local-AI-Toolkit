using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Core.Tests;

public class ChatModelTests
{
    [Fact]
    public void ChatResponse_CompletedIsSuccess()
    {
        var r = new ChatResponse { Content = "ok", Model = "m", Status = ChatCompletionStatus.Completed };
        Assert.True(r.IsSuccess);
    }

    [Fact]
    public void ChatResponse_LengthLimitedIsNotSuccess()
    {
        var r = new ChatResponse { Content = "partial", Model = "m", Status = ChatCompletionStatus.LengthLimited, FinishReason = "length" };
        Assert.False(r.IsSuccess);
    }

    [Fact]
    public void UsageMetrics_TotalIsComputed()
    {
        var u = new UsageMetrics { PromptTokenCount = 3, CompletionTokenCount = 4 };
        Assert.Equal(7, u.TotalTokenCount);
    }

    [Fact]
    public void ChatRequestOptions_HasExpectedDefaults()
    {
        var o = ChatRequestOptions.Default;
        Assert.Equal(0.1, o.Temperature);
        Assert.Equal(4096, o.ContextWindow);
        Assert.Equal(TimeSpan.FromMinutes(15), o.KeepAlive);
        Assert.Null(o.MaxOutputTokens);
    }
}
