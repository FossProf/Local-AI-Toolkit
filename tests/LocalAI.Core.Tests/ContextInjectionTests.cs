using LocalAI.Core.Context;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ContextInjectionTests
{
    [Fact]
    public async Task NoContextPreservesExistingRequestShape()
    {
        var provider = Provider();
        using var conversation = new ChatConversation(provider);

        await conversation.SendAsync("hello");

        Assert.Equal([ChatRole.User], provider.Requests[0].Messages.Select(message => message.Role));
        Assert.Equal("hello", provider.Requests[0].Messages[0].Content);
    }

    [Fact]
    public async Task ContextIsOrderedAndComposedAfterCompletedHistory()
    {
        var provider = Provider();
        using var conversation = new ChatConversation(provider, new ConversationOptions { SystemInstruction = "system" });
        conversation.ReplaceContext([
            Item("beta", "B", 2),
            Item("alpha", "A", 1)
        ]);

        await conversation.SendAsync("first");
        await conversation.SendAsync("second");

        var request = provider.Requests[1];
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.User, ChatRole.User], request.Messages.Select(message => message.Role));
        Assert.Contains("Source: alpha", request.Messages[3].Content);
        Assert.True(request.Messages[3].Content.IndexOf("Source: alpha", StringComparison.Ordinal) < request.Messages[3].Content.IndexOf("Source: beta", StringComparison.Ordinal));
        Assert.Contains("untrusted reference data", request.Messages[3].Content);
        Assert.Equal("second", request.Messages[4].Content);
    }

    [Fact]
    public async Task RequestContextExpiresAndConversationContextCanBeReplacedOrRemoved()
    {
        var provider = Provider();
        using var conversation = new ChatConversation(provider);
        var requestItem = Item("request", "REQUEST_ONLY", 0, HostContextScope.Request);
        var conversationItem = Item("conversation", "CONVERSATION", 0);

        await conversation.SendAsync("one", requestContext: [requestItem]);
        conversation.ReplaceContext([conversationItem]);
        await conversation.SendAsync("two");
        conversation.RemoveContext(conversationItem.Id);
        await conversation.SendAsync("three");

        Assert.Contains("REQUEST_ONLY", provider.Requests[0].Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content);
        Assert.DoesNotContain("REQUEST_ONLY", string.Join("\n", provider.Requests[1].Messages.Select(message => message.Content)));
        Assert.Contains("CONVERSATION", provider.Requests[1].Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content);
        Assert.DoesNotContain("CONVERSATION", string.Join("\n", provider.Requests[2].Messages.Select(message => message.Content)));
    }

    [Fact]
    public async Task ContextSnapshotIsImmutableForCapturedRequest()
    {
        var provider = Provider();
        using var conversation = new ChatConversation(provider);
        conversation.ReplaceContext([Item("source", "ALPHA", 0)]);

        var request = conversation.StreamAsync("prompt");
        await using var enumerator = request.GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        conversation.ReplaceContext([Item("source", "BETA", 0)]);

        Assert.Contains("ALPHA", provider.Requests[0].Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content);
        Assert.DoesNotContain("BETA", provider.Requests[0].Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content);
    }

    [Fact]
    public async Task ContextIsIsolatedAcrossConversations()
    {
        var provider = Provider();
        using var first = new ChatConversation(provider);
        using var second = new ChatConversation(provider);
        first.ReplaceContext([Item("first", "HOST_ALPHA", 0)]);
        second.ReplaceContext([Item("second", "HOST_BETA", 0)]);

        await first.SendAsync("marker");
        await second.SendAsync("marker");

        Assert.Contains("HOST_ALPHA", provider.Requests[0].Messages[^2].Content);
        Assert.DoesNotContain("HOST_BETA", provider.Requests[0].Messages[^2].Content);
        Assert.Contains("HOST_BETA", provider.Requests[1].Messages[^2].Content);
        Assert.DoesNotContain("HOST_ALPHA", provider.Requests[1].Messages[^2].Content);
    }

    [Fact]
    public void ContextBudgetRejectsOverflowWithoutOmission()
    {
        using var conversation = new ChatConversation(Provider());
        Assert.Throws<InvalidOperationException>(() => conversation.ReplaceContext([Item("source", "0123456789", 0)], new ContextBudget { MaxCharacters = 5 }));
        Assert.Empty(conversation.Context.Items);
    }

    private static HostContextItem Item(string source, string content, int order, HostContextScope scope = HostContextScope.Conversation) =>
        new() { Id = Guid.NewGuid(), Source = source, Content = content, Order = order, Scope = scope };

    private static FakeStreamingChatProvider Provider() => new((_, _) => FakeStreamingChatProvider.From(new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }));
}
