using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Core.Tests;

public class ConversationS41Tests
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
    public async Task R01_EnumerationOnlyCancellation_CancelsTurn()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeStreamingChatProvider((_, ct) =>
            FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "partial" }, gate.Task, ct));
        var conversation = new ChatConversation(provider);

        using var cts = new CancellationTokenSource();
        var updates = new List<ConversationStreamUpdate>();
        await foreach (var update in conversation.StreamAsync("q").WithCancellation(cts.Token))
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R01_CombinedCancellationTokens_AreHonoredAndNextTurnSucceeds(bool cancelMethodToken)
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new FakeStreamingChatProvider((_, ct) =>
        {
            calls++;
            return calls == 1
                ? FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "partial" }, gate.Task, ct)
                : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "next" }, Terminal());
        });
        var conversation = new ChatConversation(provider);

        using var methodCts = new CancellationTokenSource();
        using var enumeratorCts = new CancellationTokenSource();
        var updates = new List<ConversationStreamUpdate>();
        await foreach (var update in conversation.StreamAsync("q", methodCts.Token).WithCancellation(enumeratorCts.Token))
        {
            updates.Add(update);
            if (updates.Count == 1)
            {
                if (cancelMethodToken)
                {
                    methodCts.Cancel();
                }
                else
                {
                    enumeratorCts.Cancel();
                }
            }
        }

        var terminal = Assert.IsType<ConversationTurnCompleted>(updates[^1]);
        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.True(next.IsCommitted);
        Assert.Equal(3, conversation.History.Count);
        Assert.Equal("next", conversation.History[1].Content);
    }

    [Fact]
    public async Task R02_ProviderDisposeThrows_ClassifiesFailureResetsStateAndAllowsNextTurn()
    {
        var first = new ScriptedEnumerable(
            [new ChatStreamDelta { Content = "hello" }, Terminal()],
            onDispose: () => throw new InvalidOperationException("boom"));
        var calls = 0;
        var provider = new FakeStreamingChatProvider((_, _) =>
        {
            calls++;
            return calls == 1
                ? first
                : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "next" }, Terminal());
        });
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.ProviderError, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.False(result.IsSuccess);
        Assert.Contains("cleanup failed", result.ErrorMessage);
        Assert.Equal("hello", result.PartialContent);
        Assert.Single(conversation.History);
        Assert.Equal("q", conversation.History[0].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.True(next.IsCommitted);
        Assert.Equal(3, conversation.History.Count);
        Assert.Equal(ChatRole.Assistant, conversation.History[^1].Role);
    }

    [Fact]
    public async Task R02_ProviderDisposeCancelled_ClassifiesCancelled()
    {
        var first = new ScriptedEnumerable(
            [new ChatStreamDelta { Content = "hello" }, Terminal()],
            onDispose: () => throw new OperationCanceledException());
        var provider = new FakeStreamingChatProvider((_, _) => first);
        var conversation = new ChatConversation(provider);

        var result = await conversation.SendAsync("q");

        Assert.Equal(ConversationTurnOutcome.Cancelled, result.Outcome);
        Assert.Equal(AiProviderErrorCategory.Cancelled, result.ErrorCategory);
        Assert.False(result.IsCommitted);
        Assert.Single(conversation.History);
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    [Fact]
    public async Task R03_ProviderResourcesReleasedBeforeTerminal_AndNoDuplicateTerminal()
    {
        var scripted = new ScriptedEnumerable([new ChatStreamDelta { Content = "a" }, Terminal()]);
        var provider = new FakeStreamingChatProvider((_, _) => scripted);
        var conversation = new ChatConversation(provider);

        var updates = new List<ConversationStreamUpdate>();
        await foreach (var update in conversation.StreamAsync("q"))
        {
            updates.Add(update);
            if (update is ConversationTurnCompleted)
            {
                Assert.True(scripted.Disposed);
                Assert.Equal(ConversationState.Idle, conversation.State);
            }
        }

        Assert.Single(updates.OfType<ConversationTurnCompleted>());
        Assert.Equal(1, scripted.DisposeCount);
        Assert.Equal(2, conversation.History.Count);
    }

    [Fact]
    public async Task R03_ConsumerStopsAfterTerminal_DoesNotDoubleCleanup()
    {
        var scripted = new ScriptedEnumerable([new ChatStreamDelta { Content = "a" }, Terminal()]);
        var provider = new FakeStreamingChatProvider((_, _) => scripted);
        var conversation = new ChatConversation(provider);

        var enumerator = conversation.StreamAsync("q").GetAsyncEnumerator();
        while (await enumerator.MoveNextAsync())
        {
            if (enumerator.Current is ConversationTurnCompleted)
            {
                break;
            }
        }

        await enumerator.DisposeAsync();

        Assert.True(scripted.Disposed);
        Assert.Equal(1, scripted.DisposeCount);
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    [Fact]
    public async Task R03_EarlyEnumerationDisposal_CleansUpAndAllowsNextTurn()
    {
        var scripted = new ScriptedEnumerable([new ChatStreamDelta { Content = "abandoned" }, Terminal()]);
        var calls = 0;
        var provider = new FakeStreamingChatProvider((_, _) =>
        {
            calls++;
            return calls == 1
                ? scripted
                : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "next" }, Terminal());
        });
        var conversation = new ChatConversation(provider);

        var enumerator = conversation.StreamAsync("first").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(ConversationState.Streaming, conversation.State);

        await enumerator.DisposeAsync();

        Assert.True(scripted.Disposed);
        Assert.Equal(ConversationState.Idle, conversation.State);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.Equal(3, conversation.History.Count);
        Assert.Equal("first", conversation.History[0].Content);
    }

    [Fact]
    public async Task R04_ResetBeforeTerminalBoundary_InvalidatesAndDoesNotCommit()
    {
        var cleanupStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scripted = new ScriptedEnumerable(
            [new ChatStreamDelta { Content = "completed content" }, Terminal()],
            onDispose: () => new ValueTask(cleanupGate.Task),
            onDisposeStarting: () => cleanupStarted.TrySetResult(true));
        var calls = 0;
        var provider = new FakeStreamingChatProvider((_, _) =>
        {
            calls++;
            return calls == 1
                ? scripted
                : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "next" }, Terminal());
        });
        var conversation = new ChatConversation(provider, new ConversationOptions { SystemInstruction = "sys" });

        var enumerator = conversation.StreamAsync("q").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        var pending = enumerator.MoveNextAsync();
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        conversation.Reset();
        cleanupGate.TrySetResult(true);

        Assert.True(await pending);
        var terminal = Assert.IsType<ConversationTurnCompleted>(enumerator.Current);
        await enumerator.DisposeAsync();

        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);
        Assert.False(terminal.Result.IsSuccess);
        Assert.Single(conversation.History);
        Assert.Equal(ChatRole.System, conversation.History[0].Role);
        Assert.Equal("sys", conversation.History[0].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.True(next.IsCommitted);
    }

    [Fact]
    public async Task R04_CancelBeforeTerminalBoundary_InvalidatesAndDoesNotCommit()
    {
        var cleanupStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scripted = new ScriptedEnumerable(
            [new ChatStreamDelta { Content = "completed content" }, Terminal()],
            onDispose: () => new ValueTask(cleanupGate.Task),
            onDisposeStarting: () => cleanupStarted.TrySetResult(true));
        var calls = 0;
        var provider = new FakeStreamingChatProvider((_, _) =>
        {
            calls++;
            return calls == 1
                ? scripted
                : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "next" }, Terminal());
        });
        var conversation = new ChatConversation(provider);

        var enumerator = conversation.StreamAsync("q").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        var pending = enumerator.MoveNextAsync();
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        conversation.Cancel();
        cleanupGate.TrySetResult(true);

        Assert.True(await pending);
        var terminal = Assert.IsType<ConversationTurnCompleted>(enumerator.Current);
        await enumerator.DisposeAsync();

        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);
        Assert.Single(conversation.History);
        Assert.Equal("q", conversation.History[0].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.True(next.IsCommitted);
    }

    [Fact]
    public async Task R05_CancelActiveTurn_PreservesHistoryAndPartialOutput()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var provider = new FakeStreamingChatProvider((_, ct) =>
        {
            calls++;
            return calls == 1
                ? FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "partial" }, gate.Task, ct)
                : FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "next" }, Terminal());
        });
        var conversation = new ChatConversation(provider);

        var enumerator = conversation.StreamAsync("q").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(ConversationState.Streaming, conversation.State);

        conversation.Cancel();
        conversation.Cancel();

        ConversationTurnCompleted? terminal = null;
        while (await enumerator.MoveNextAsync())
        {
            if (enumerator.Current is ConversationTurnCompleted completed)
            {
                terminal = completed;
            }
        }

        await enumerator.DisposeAsync();

        Assert.NotNull(terminal);
        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal!.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);
        Assert.Equal("partial", terminal.Result.PartialContent);
        Assert.Single(conversation.History);
        Assert.Equal("q", conversation.History[0].Content);
        Assert.Equal(ConversationState.Idle, conversation.State);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.True(next.IsCommitted);
        Assert.Equal(3, conversation.History.Count);
    }

    [Fact]
    public async Task R04_DisposeDuringActiveStream_CancelsTurnAndRejectsNewOperations()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new FakeStreamingChatProvider((_, ct) =>
            FakeStreamingChatProvider.BlockAfter(new ChatStreamDelta { Content = "partial" }, gate.Task, ct));
        var conversation = new ChatConversation(provider);

        var enumerator = conversation.StreamAsync("q").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(ConversationState.Streaming, conversation.State);

        conversation.Dispose();

        ConversationTurnCompleted? terminal = null;
        while (await enumerator.MoveNextAsync())
        {
            if (enumerator.Current is ConversationTurnCompleted completed)
            {
                terminal = completed;
            }
        }

        await enumerator.DisposeAsync();

        Assert.NotNull(terminal);
        Assert.Equal(ConversationTurnOutcome.Cancelled, terminal!.Result.Outcome);
        Assert.False(terminal.Result.IsCommitted);
        Assert.Equal("partial", terminal.Result.PartialContent);
        Assert.Single(conversation.History);
        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Throws<ObjectDisposedException>(() => conversation.StreamAsync("next"));
    }

    [Fact]
    public async Task R05_CancelWhenIdle_IsSafeAndIdempotent()
    {
        var provider = new FakeStreamingChatProvider((_, _) =>
            FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "a" }, Terminal()));
        var conversation = new ChatConversation(provider, new ConversationOptions { SystemInstruction = "sys" });

        conversation.Cancel();
        conversation.Cancel();

        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Single(conversation.History);

        var result = await conversation.SendAsync("q");
        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task R05_CancelAfterCompletedTurn_DoesNotClearHistory()
    {
        var provider = new FakeStreamingChatProvider((_, _) =>
            FakeStreamingChatProvider.From(new ChatStreamDelta { Content = "a" }, Terminal()));
        var conversation = new ChatConversation(provider);

        await conversation.SendAsync("q");
        var before = conversation.History.Count;

        conversation.Cancel();

        Assert.Equal(before, conversation.History.Count);
        Assert.Equal(ConversationState.Idle, conversation.State);
    }

    private sealed class ScriptedEnumerable : IAsyncEnumerable<ChatStreamEvent>
    {
        private readonly ChatStreamEvent[] _events;
        private readonly Func<ValueTask>? _onDispose;
        private readonly Action? _onDisposeStarting;

        public ScriptedEnumerable(
            ChatStreamEvent[] events,
            Func<ValueTask>? onDispose = null,
            Action? onDisposeStarting = null)
        {
            _events = events;
            _onDispose = onDispose;
            _onDisposeStarting = onDisposeStarting;
        }

        public int DisposeCount { get; private set; }
        public bool Disposed => DisposeCount > 0;

        public IAsyncEnumerator<ChatStreamEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator(this, cancellationToken);

        private sealed class Enumerator : IAsyncEnumerator<ChatStreamEvent>
        {
            private readonly ScriptedEnumerable _parent;
            private readonly CancellationToken _cancellationToken;
            private int _index = -1;

            public Enumerator(ScriptedEnumerable parent, CancellationToken cancellationToken)
            {
                _parent = parent;
                _cancellationToken = cancellationToken;
            }

            public ChatStreamEvent Current { get; private set; } = null!;

            public async ValueTask<bool> MoveNextAsync()
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (_index + 1 >= _parent._events.Length)
                {
                    return false;
                }

                _index++;
                Current = _parent._events[_index];
                await Task.Yield();
                return true;
            }

            public async ValueTask DisposeAsync()
            {
                _parent.DisposeCount++;
                _parent._onDisposeStarting?.Invoke();
                if (_parent._onDispose is not null)
                {
                    await _parent._onDispose();
                }
            }
        }
    }
}
