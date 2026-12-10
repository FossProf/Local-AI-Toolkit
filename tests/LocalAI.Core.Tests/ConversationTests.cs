using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Core.Tests;

public class ConversationTests
{
    private static ChatStreamCompleted Terminal(
        ChatCompletionStatus status = ChatCompletionStatus.Completed,
        string model = "fake-model",
        string? finishReason = "stop") => new()
        {
            Model = model,
            Status = status,
            FinishReason = finishReason,
            Usage = new UsageMetrics { PromptTokenCount = 3, CompletionTokenCount = 2 },
            Timing = new TimingMetrics { EvalDuration = TimeSpan.FromMilliseconds(10) }
        };

    [Fact]
    public async Task CompletedTurn_CommitsUserAndAssistant()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "Hello" },
            new ChatStreamDelta { Content = " world" },
            Terminal(model: "m")));

        var conversation = new ChatConversation(provider, new ConversationOptions { Model = "m" });
        var result = await conversation.SendAsync("hi");

        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
        Assert.True(result.IsSuccess);
        Assert.True(result.IsCommitted);
        Assert.Equal("Hello world", result.PartialContent);
        Assert.Equal("Hello world", result.CommittedAssistantMessage!.Content);
        Assert.Equal("m", result.Model);
        Assert.Equal(ChatCompletionStatus.Completed, result.CompletionStatus);
        Assert.Equal(3, result.Usage!.PromptTokenCount);
        Assert.Equal(2, result.Usage.CompletionTokenCount);
        Assert.Equal(TimeSpan.FromMilliseconds(10), result.Timing!.EvalDuration);

        Assert.Equal(2, conversation.History.Count);
        Assert.Equal(ChatRole.User, conversation.History[0].Role);
        Assert.Equal("hi", conversation.History[0].Content);
        Assert.Equal(ChatRole.Assistant, conversation.History[1].Role);
        Assert.Equal("Hello world", conversation.History[1].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Single(provider.Requests);
        Assert.Equal("hi", provider.Requests[0].Messages.Single().Content);
    }

    [Fact]
    public async Task StreamingUpdates_AreDeliveredBeforeTerminal()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "a" },
            new ChatStreamDelta { Reasoning = "r" },
            new ChatStreamDelta { Content = "b" },
            Terminal()));

        var conversation = new ChatConversation(provider);
        var updates = new List<ConversationStreamUpdate>();
        await foreach (var update in conversation.StreamAsync("go"))
        {
            updates.Add(update);
            Assert.True(conversation.State == ConversationState.Streaming || update.IsTerminal);
        }

        Assert.Equal(3, updates.Count(u => u is ConversationDelta));
        Assert.Equal("a", Assert.IsType<ConversationDelta>(updates[0]).Content);
        Assert.Equal("r", Assert.IsType<ConversationDelta>(updates[1]).Reasoning);
        Assert.Equal("b", Assert.IsType<ConversationDelta>(updates[2]).Content);
        var terminal = Assert.IsType<ConversationTurnCompleted>(updates[^1]);
        Assert.Equal(ConversationTurnOutcome.Completed, terminal.Result.Outcome);
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    [Fact]
    public async Task LengthLimited_DoesNotCommitAssistant()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "partial" },
            Terminal(ChatCompletionStatus.LengthLimited, finishReason: "length")));

        var conversation = new ChatConversation(provider);
        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.LengthLimited, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.False(result.IsSuccess);
        Assert.Equal("partial", result.PartialContent);
        Assert.Null(result.CommittedAssistantMessage);
        Assert.Single(conversation.History);
        Assert.Equal(ChatRole.User, conversation.History[0].Role);
    }

    [Fact]
    public async Task FailedGeneration_DoesNotCommitAssistant()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "partial" },
            Terminal(ChatCompletionStatus.Failed, finishReason: "content_filter")));

        var conversation = new ChatConversation(provider);
        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.FailedGeneration, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.Null(result.CommittedAssistantMessage);
        Assert.Single(conversation.History);
    }

    [Fact]
    public async Task CancelledTurn_DoesNotCommitAndPreservesUserMessage()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeStreamingChatProvider((_, ct) => FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "partial" }, gate.Task, ct));
        var conversation = new ChatConversation(provider);

        using var cts = new CancellationTokenSource();
        var updates = new List<ConversationStreamUpdate>();
        await foreach (var update in conversation.StreamAsync("q", cts.Token))
        {
            updates.Add(update);
            if (updates.Count == 1)
            {
                cts.Cancel();
            }
        }

        var terminal = Assert.IsType<ConversationTurnCompleted>(updates[^1]);
        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);
        Assert.Equal("partial", terminal.Result.PartialContent);
        Assert.Single(conversation.History);
        Assert.Equal("q", conversation.History[0].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    [Fact]
    public async Task CancelledTurn_IsExcludedFromSubsequentInferenceRequest()
    {
        var firstGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCount = 0;
        var provider = new FakeStreamingChatProvider((_, ct) => Interlocked.Increment(ref requestCount) == 1
            ? FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "A_PARTIAL" }, firstGate.Task, ct)
            : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "S85_RECOVERY_OK" }, Terminal()));
        using var cancellation = new CancellationTokenSource();
        var conversation = new ChatConversation(provider);

        var first = conversation.StreamAsync("MARKER_A", cancellation.Token).GetAsyncEnumerator();
        Assert.True(await first.MoveNextAsync());
        cancellation.Cancel();
        ConversationTurnCompleted? firstTerminal = null;
        while (await first.MoveNextAsync())
        {
            if (first.Current is ConversationTurnCompleted completed) firstTerminal = completed;
        }
        await first.DisposeAsync();

        var second = await conversation.SendAsync("S85_RECOVERY_PROMPT");

        Assert.Equal(ConversationTurnOutcome.Cancelled, firstTerminal!.Result.Outcome);
        Assert.Equal(ConversationTurnOutcome.Completed, second.Outcome);
        Assert.Equal("S85_RECOVERY_OK", second.CommittedAssistantMessage!.Content);
        Assert.DoesNotContain(provider.Requests[1].Messages, message => message.Content.Contains("MARKER_A", StringComparison.Ordinal));
        Assert.Equal("S85_RECOVERY_PROMPT", provider.Requests[1].Messages.Single().Content);
    }

    [Fact]
    public async Task LateProviderFragmentsAfterCancellationAreNotPublished()
    {
        using var cancellation = new CancellationTokenSource();
        var provider = new FakeStreamingChatProvider((_, _) => LateFragments());
        var conversation = new ChatConversation(provider);
        var updates = new List<ConversationStreamUpdate>();

        await foreach (var update in conversation.StreamAsync("MARKER_A", cancellation.Token))
        {
            updates.Add(update);
            if (update is ConversationDelta)
            {
                cancellation.Cancel();
            }
        }

        Assert.Equal("A_PARTIAL", Assert.IsType<ConversationDelta>(updates[0]).Content);
        Assert.DoesNotContain(updates.OfType<ConversationDelta>(), update => update.Content == "LATE_A");
        Assert.Equal(ConversationTurnOutcome.Cancelled, Assert.IsType<ConversationTurnCompleted>(updates[^1]).Result.Outcome);

        static async IAsyncEnumerable<ChatStreamEvent> LateFragments()
        {
            yield return new ChatStreamDelta { Content = "A_PARTIAL" };
            await Task.Yield();
            yield return new ChatStreamDelta { Content = "LATE_A" };
            yield return Terminal();
        }
    }

    [Fact]
    public async Task ProviderError_DoesNotCommitAndPreservesUserMessage()
    {
        var provider = new FakeStreamingChatProvider((_, _) => throw new AiProviderException(AiProviderErrorCategory.ProviderRejected, "rejected"));
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.ProviderError, result.Outcome);
        Assert.Equal(AiProviderErrorCategory.ProviderRejected, result.ErrorCategory);
        Assert.False(result.IsCommitted);
        Assert.Single(conversation.History);
        Assert.Equal("q", conversation.History[0].Content);
    }

    [Fact]
    public async Task ProviderTimeout_MapsToTimedOut()
    {
        var provider = new FakeStreamingChatProvider((_, _) => throw new AiProviderException(AiProviderErrorCategory.Timeout, "timeout", isTransient: true));
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.TimedOut, result.Outcome);
        Assert.Equal(AiProviderErrorCategory.Timeout, result.ErrorCategory);
        Assert.False(result.IsCommitted);
    }

    [Fact]
    public async Task ProviderEndsWithoutTerminal_MapsToProviderError()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "partial" }));
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.ProviderError, result.Outcome);
        Assert.Equal(AiProviderErrorCategory.MalformedResponse, result.ErrorCategory);
        Assert.Equal("partial", result.PartialContent);
        Assert.False(result.IsCommitted);
        Assert.Single(conversation.History);
    }

    [Fact]
    public async Task OverlappingSubmission_IsRejected()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeStreamingChatProvider((_, ct) => FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "x" }, gate.Task, ct));
        var conversation = new ChatConversation(provider);

        var enumerator = conversation.StreamAsync("first").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(ConversationState.Streaming, conversation.State);

        await Assert.ThrowsAsync<InvalidOperationException>(() => conversation.SendAsync("second"));
        Assert.Single(conversation.History);
        Assert.Equal("first", conversation.History[0].Content);

        await enumerator.DisposeAsync();
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    [Fact]
    public async Task ResetDuringStreaming_CancelsAndClearsHistory()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeStreamingChatProvider((_, ct) => FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "x" }, gate.Task, ct));
        var conversation = new ChatConversation(provider, new ConversationOptions { SystemInstruction = "be brief" });

        var enumerator = conversation.StreamAsync("first").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(ConversationState.Streaming, conversation.State);

        conversation.Reset();

        ConversationTurnCompleted? terminal = null;
        while (await enumerator.MoveNextAsync())
        {
            if (enumerator.Current is ConversationTurnCompleted completed)
            {
                terminal = completed;
            }
        }

        Assert.NotNull(terminal);
        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal!.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);
        Assert.Single(conversation.History);
        Assert.Equal(ChatRole.System, conversation.History[0].Role);
        Assert.Equal("be brief", conversation.History[0].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    [Fact]
    public async Task IsolatedSessions_DoNotShareHistory()
    {
        var providerA = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "a" }, Terminal()));
        var providerB = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "b" }, Terminal()));

        var a = new ChatConversation(providerA);
        var b = new ChatConversation(providerB);
        await a.SendAsync("qa");
        await b.SendAsync("qb");

        Assert.Equal(2, a.History.Count);
        Assert.Equal(2, b.History.Count);
        Assert.Equal("qa", a.History[0].Content);
        Assert.Equal("qb", b.History[0].Content);
        Assert.Equal("a", a.History[1].Content);
        Assert.Equal("b", b.History[1].Content);
    }

    [Fact]
    public async Task Reset_ClearsAndRetainsSystemInstruction()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "a" }, Terminal()));
        var conversation = new ChatConversation(provider, new ConversationOptions { SystemInstruction = "sys" });
        await conversation.SendAsync("q");
        Assert.Equal(3, conversation.History.Count);

        conversation.Reset();

        Assert.Single(conversation.History);
        Assert.Equal(ChatRole.System, conversation.History[0].Role);
        Assert.Equal("sys", conversation.History[0].Content);
    }

    [Fact]
    public async Task ClientMetrics_MeasureFirstContentAndReasoning()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(
            new ChatStreamDelta { Content = "" },
            new ChatStreamDelta { Content = "a" },
            new ChatStreamDelta { Reasoning = "r" },
            Terminal()));
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.NotNull(result.ClientMetrics.Elapsed);
        Assert.NotNull(result.ClientMetrics.TimeToFirstContent);
        Assert.NotNull(result.ClientMetrics.TimeToFirstReasoning);
        Assert.True(result.ClientMetrics.TimeToFirstContent <= result.ClientMetrics.Elapsed);
        Assert.True(result.ClientMetrics.TimeToFirstReasoning <= result.ClientMetrics.Elapsed);
    }

    [Fact]
    public async Task MissingFirstContentTiming_IsUnavailable()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From(Terminal()));
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.Null(result.ClientMetrics.TimeToFirstContent);
        Assert.Null(result.ClientMetrics.TimeToFirstReasoning);
        Assert.NotNull(result.ClientMetrics.Elapsed);
    }

    [Fact]
    public void ConversationState_DefaultsToIdle()
    {
        var provider = new FakeStreamingChatProvider((_, _) => FakeStreamingChatProvider.From());
        var conversation = new ChatConversation(provider);
        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Empty(conversation.History);
    }
}
