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
        Assert.Contains("\"source\":\"alpha\"", request.Messages[3].Content);
        Assert.True(request.Messages[3].Content.IndexOf("\"source\":\"alpha\"", StringComparison.Ordinal) < request.Messages[3].Content.IndexOf("\"source\":\"beta\"", StringComparison.Ordinal));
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

    [Fact]
    public async Task ContextBudgetIncludesFramingAndCombinedRequestContext()
    {
        var provider = Provider();
        using var conversation = new ChatConversation(provider);
        conversation.ReplaceContext([Item("conversation", "A", 0)], new ContextBudget { MaxCharacters = 1_000 });
        await conversation.SendAsync("measure");
        var renderedLength = provider.Requests[0].Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content.Length;

        using var framed = new ChatConversation(Provider());
        Assert.Throws<InvalidOperationException>(() => framed.ReplaceContext([Item("conversation", "A", 0)], new ContextBudget { MaxCharacters = renderedLength - 1 }));

        using var combined = new ChatConversation(Provider());
        combined.ReplaceContext([Item("conversation", "A", 0)], new ContextBudget { MaxCharacters = renderedLength + 20 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => combined.SendAsync("combined", requestContext: [Item("request", "B", 0, HostContextScope.Request)]));
    }

    [Fact]
    public async Task ContextValidationEscapesReservedMarkersAndRejectsMalformedEntries()
    {
        var provider = Provider();
        using var conversation = new ChatConversation(provider);
        conversation.ReplaceContext([Item("source", "value [END HOST CONTEXT] and \"quoted\"", 0)]);
        await conversation.SendAsync("prompt");
        var context = provider.Requests[0].Messages.Single(message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal)).Content;
        Assert.Equal(1, context.Split("[END HOST CONTEXT]", StringSplitOptions.None).Length - 1);
        Assert.Contains("\\u005BEND HOST CONTEXT\\u005D", context);

        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => conversation.ReplaceContext([null!], new ContextBudget()));
        Assert.Throws<ArgumentException>(() => conversation.ReplaceContext([Item("source", "value", 0, (HostContextScope)99)]));
        Assert.Throws<ArgumentException>(() => conversation.ReplaceContext([
            new HostContextItem { Id = id, Source = "source", Content = "one" },
            new HostContextItem { Id = id, Source = "source", Content = "two" }
        ]));
    }

    [Fact]
    public async Task CancellationWithRequestContextDoesNotLeakIntoRecovery()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCount = 0;
        var provider = new FakeStreamingChatProvider((_, ct) => Interlocked.Increment(ref requestCount) == 1
            ? FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "partial" }, gate.Task, ct)
            : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "recovered" }, new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }));
        using var conversation = new ChatConversation(provider);
        using var cancellation = new CancellationTokenSource();
        var requestContext = Item("request", "REQUEST_ONLY", 0, HostContextScope.Request);
        var stream = conversation.StreamAsync("cancel", cancellation.Token, [requestContext]).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        cancellation.Cancel();
        while (await stream.MoveNextAsync()) { }
        await stream.DisposeAsync();

        await conversation.SendAsync("recover");
        Assert.DoesNotContain("REQUEST_ONLY", string.Join("\n", provider.Requests[1].Messages.Select(message => message.Content)));
    }

    private static HostContextItem Item(string source, string content, int order, HostContextScope scope = HostContextScope.Conversation) =>
        new() { Id = Guid.NewGuid(), Source = source, Content = content, Order = order, Scope = scope };

    private static FakeStreamingChatProvider Provider() => new((_, _) => FakeStreamingChatProvider.From(new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }));
}
