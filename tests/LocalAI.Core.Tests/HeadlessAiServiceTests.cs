using LocalAI.Core.Abstractions;
using LocalAI.Core.Context;
using LocalAI.Core.Headless;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class HeadlessAiServiceTests
{
    [Fact]
    public async Task ExecutesStatelessRequestWithProfileAndContext()
    {
        using var provider = new HeadlessFakeProvider
        {
            Response = new ChatResponse { Content = "HEADLESS_OK", Model = "fake", Status = ChatCompletionStatus.Completed }
        };
        var service = new HeadlessAiService(provider);
        var profile = Profile("profile", "profile instruction");
        var request = new HeadlessAiRequest
        {
            Input = "first",
            Profile = profile,
            Defaults = Defaults(),
            Context = [Item("alpha")]
        };

        var first = await service.ExecuteAsync(request);
        var second = await service.ExecuteAsync(request with { Input = "second", Context = null });

        Assert.Equal(HeadlessExecutionOutcome.Completed, first.Outcome);
        Assert.Equal("HEADLESS_OK", first.Content);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.User], provider.Requests[0].Messages.Select(message => message.Role));
        Assert.Contains("alpha", provider.Requests[0].Messages[1].Content);
        Assert.DoesNotContain("alpha", string.Join("\n", provider.Requests[1].Messages.Select(message => message.Content)));
        Assert.DoesNotContain("first", provider.Requests[1].Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task ExplicitOverridesWinAndNoPersistenceIsIntroduced()
    {
        using var provider = new HeadlessFakeProvider();
        var service = new HeadlessAiService(provider);
        await service.ExecuteAsync(new HeadlessAiRequest
        {
            Input = "input",
            Profile = Profile("profile", "profile instruction", "profile-model"),
            Defaults = Defaults("default-model"),
            Overrides = new ProfileResolutionOverrides
            {
                SystemInstruction = "override instruction",
                Model = "override-model",
                Options = new ChatRequestOptions { MaxOutputTokens = 11 }
            }
        });

        var request = provider.Requests.Single();
        Assert.Equal("override-model", request.Model);
        Assert.Equal("override instruction", request.Messages[0].Content);
        Assert.Equal(11, request.Options!.MaxOutputTokens);
        Assert.DoesNotContain(request.Messages, message => message.Content.Contains("profile-model", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CapturesImmutableRequestSnapshotBeforeProviderExecution()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new HeadlessFakeProvider
        {
            Send = async (_, cancellationToken) =>
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(cancellationToken);
                return new ChatResponse { Content = "ok", Model = "fake", Status = ChatCompletionStatus.Completed };
            }
        };
        var items = new List<HostContextItem> { Item("before") };
        var task = new HeadlessAiService(provider).ExecuteAsync(new HeadlessAiRequest { Input = "input", Context = items });
        await entered.Task;
        items.Clear();
        release.TrySetResult(true);
        await task;

        Assert.Contains("before", provider.Requests.Single().Messages[0].Content);
    }

    [Fact]
    public async Task StreamingPreservesReasoningUsageAndLengthOutcome()
    {
        using var provider = new HeadlessFakeProvider
        {
            Stream = (_, _) => FakeStreamingChatProvider.From(
                new ChatStreamDelta { Content = "answer", Reasoning = "thought" },
                new ChatStreamCompleted
                {
                    Model = "fake",
                    Status = ChatCompletionStatus.LengthLimited,
                    Usage = new UsageMetrics { PromptTokenCount = 2, CompletionTokenCount = 3 }
                })
        };
        var updates = await new HeadlessAiService(provider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "input" })
            .ToListAsync();
        var result = Assert.IsType<HeadlessAiCompleted>(updates[^1]).Result;

        Assert.Equal("answer", result.Content);
        Assert.Equal("thought", result.ReasoningContent);
        Assert.Equal(HeadlessExecutionOutcome.LengthLimited, result.Outcome);
        Assert.False(result.IsSuccess);
        Assert.Equal(5, result.Usage!.TotalTokenCount);
    }

    [Fact]
    public async Task CancellationTimeoutAndProviderFailuresRemainTyped()
    {
        using var provider = new HeadlessFakeProvider
        {
            Send = (_, cancellationToken) => throw new OperationCanceledException(cancellationToken),
            Exception = new AiProviderException(AiProviderErrorCategory.Timeout, "deadline")
        };
        var service = new HeadlessAiService(provider);
        var cancelled = await service.ExecuteAsync(new HeadlessAiRequest { Input = "cancel" }, new CancellationToken(true));
        Assert.Equal(HeadlessExecutionOutcome.Cancelled, cancelled.Outcome);

        provider.Send = (_, _) => throw provider.Exception!;
        var timedOut = await service.ExecuteAsync(new HeadlessAiRequest { Input = "timeout" });
        Assert.Equal(HeadlessExecutionOutcome.TimedOut, timedOut.Outcome);
        Assert.Equal(AiProviderErrorCategory.Timeout, timedOut.ErrorCategory);
    }

    [Fact]
    public async Task EmptyContextHasZeroRenderedCostAndBorrowedProviderIsNotDisposed()
    {
        using var provider = new HeadlessFakeProvider();
        var service = new HeadlessAiService(provider);
        await service.ExecuteAsync(new HeadlessAiRequest
        {
            Input = "input",
            Context = [],
            ContextBudget = new ContextBudget { MaxCharacters = 1 }
        });

        Assert.DoesNotContain(provider.Requests.Single().Messages, message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal));
        Assert.False(provider.Disposed);
        service = null!;
    }

    [Fact]
    public async Task EarlyAbandonmentDisposesProviderEnumeratorAndNextExecutionSucceeds()
    {
        using var provider = new TrackedStreamingProvider
        {
            Streams =
            [
                [new ChatStreamDelta { Content = "partial" }],
                [new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }]
            ]
        };
        var service = new HeadlessAiService(provider);
        await using (var stream = service.ExecuteStreamingAsync(new HeadlessAiRequest { Input = "first" }).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync());
        }
        Assert.Equal(1, provider.EnumeratorDisposeCount);

        var updates = await service.ExecuteStreamingAsync(new HeadlessAiRequest { Input = "second" }).ToListAsync();
        Assert.Equal(2, provider.EnumeratorDisposeCount);
        Assert.Equal(2, provider.StreamCalls);
        Assert.Equal(HeadlessExecutionOutcome.Completed, Assert.IsType<HeadlessAiCompleted>(updates[^1]).Result.Outcome);
    }

    [Fact]
    public async Task TerminalResultIsPublishedOnlyAfterEnumeratorCleanup()
    {
        using var provider = new TrackedStreamingProvider
        {
            Streams = [[new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }]]
        };
        await using var stream = new HeadlessAiService(provider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "input" }).GetAsyncEnumerator();

        Assert.True(await stream.MoveNextAsync());
        Assert.IsType<HeadlessAiCompleted>(stream.Current);
        Assert.Equal(1, provider.EnumeratorDisposeCount);
        Assert.True(await stream.MoveNextAsync() is false);
        Assert.Equal(1, provider.EnumeratorDisposeCount);
    }

    [Fact]
    public async Task CleanupFailureCannotReportSuccessAndPreservesPartialContent()
    {
        using var provider = new TrackedStreamingProvider
        {
            ThrowOnDispose = true,
            Streams = [[new ChatStreamDelta { Content = "partial" }, new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }]]
        };
        var updates = await new HeadlessAiService(provider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "input" }).ToListAsync();
        var result = Assert.IsType<HeadlessAiCompleted>(updates[^1]).Result;

        Assert.Equal(HeadlessExecutionOutcome.Failed, result.Outcome);
        Assert.Equal("partial", result.Content);
        Assert.Equal(AiProviderErrorCategory.ProviderRejected, result.ErrorCategory);
        Assert.Equal("stream cleanup failed", result.CleanupErrorMessage);
    }

    [Fact]
    public async Task AbandonedStreamCleanupFailureRemainsVisibleToCaller()
    {
        using var provider = new TrackedStreamingProvider
        {
            ThrowOnDispose = true,
            Streams = [[new ChatStreamDelta { Content = "partial" }]]
        };
        var service = new HeadlessAiService(provider);
        await using (var stream = service.ExecuteStreamingAsync(new HeadlessAiRequest { Input = "abandon" }).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync());
        }

        Assert.Equal("stream cleanup failed", service.LastStreamCleanupFailure?.Message);
        Assert.False(provider.ProviderDisposed);
    }

    [Fact]
    public async Task CancellationRejectsLateProviderFragmentsAndAllowsSubsequentExecution()
    {
        using var provider = new TrackedStreamingProvider
        {
            Streams =
            [
                [new ChatStreamDelta { Content = "first" }, new ChatStreamDelta { Content = "late" }, new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }],
                [new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }]
            ]
        };
        using var cancellation = new CancellationTokenSource();
        await using (var stream = new HeadlessAiService(provider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "cancel" }, cancellation.Token).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync());
            cancellation.Cancel();
            Assert.True(await stream.MoveNextAsync());
            var terminal = Assert.IsType<HeadlessAiCompleted>(stream.Current).Result;
            Assert.Equal(HeadlessExecutionOutcome.Cancelled, terminal.Outcome);
            Assert.Equal("first", terminal.Content);
        }

        var recovery = await new HeadlessAiService(provider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "recover" }).ToListAsync();
        Assert.Equal(HeadlessExecutionOutcome.Completed, Assert.IsType<HeadlessAiCompleted>(recovery[^1]).Result.Outcome);
    }

    [Fact]
    public async Task AcquisitionFailureAndMalformedEofAreTypedTerminalResults()
    {
        using var disposedProvider = new TrackedStreamingProvider { ThrowOnAcquire = true };
        var disposed = await new HeadlessAiService(disposedProvider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "disposed" }).ToListAsync();
        Assert.Equal(AiProviderErrorCategory.Disposed, Assert.IsType<HeadlessAiCompleted>(disposed[^1]).Result.ErrorCategory);

        using var malformedProvider = new TrackedStreamingProvider
        {
            Streams = [[new ChatStreamDelta { Content = "partial" }]]
        };
        var malformed = await new HeadlessAiService(malformedProvider)
            .ExecuteStreamingAsync(new HeadlessAiRequest { Input = "eof" }).ToListAsync();
        var result = Assert.IsType<HeadlessAiCompleted>(malformed[^1]).Result;
        Assert.Equal(HeadlessExecutionOutcome.Failed, result.Outcome);
        Assert.Equal(AiProviderErrorCategory.MalformedResponse, result.ErrorCategory);
        Assert.Equal("partial", result.Content);
    }

    [Fact]
    public async Task StreamingCapturesRequestSnapshotBeforeEnumerationAndNeverDisposesProvider()
    {
        using var provider = new TrackedStreamingProvider
        {
            Streams = [[new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed }]]
        };
        var item = Item("before");
        var items = new List<HostContextItem> { item };
        var service = new HeadlessAiService(provider);
        var stream = service.ExecuteStreamingAsync(new HeadlessAiRequest { Input = "input", Context = items });
        items.Clear();
        await stream.ToListAsync();

        Assert.Contains("before", provider.Requests.Single().Messages[0].Content);
        Assert.False(provider.ProviderDisposed);
    }

    private static AiProfile Profile(string name, string instruction, string? model = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        SystemInstruction = instruction,
        Model = model,
        Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) },
        CreatedAtUtc = DateTimeOffset.UtcNow,
        UpdatedAtUtc = DateTimeOffset.UtcNow,
        Revision = 0
    };

    private static ProfileResolutionDefaults Defaults(string model = "default-model") => new()
    {
        Model = model,
        Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) }
    };

    private static HostContextItem Item(string value) => new()
    {
        Id = Guid.NewGuid(), Source = "synthetic", Content = value, Scope = HostContextScope.Request
    };

    private sealed class HeadlessFakeProvider : IStreamingChatProvider
    {
        public Func<ChatRequest, CancellationToken, Task<ChatResponse>>? Send { get; set; }
        public Func<ChatRequest, CancellationToken, IAsyncEnumerable<ChatStreamEvent>>? Stream { get; set; }
        public Exception? Exception { get; set; }
        public ChatResponse Response { get; set; } = new() { Content = "answer", Model = "fake", Status = ChatCompletionStatus.Completed };
        public List<ChatRequest> Requests { get; } = [];
        public bool Disposed { get; private set; }
        public string ProviderId => "fake";

        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Send is not null) return Send(request, cancellationToken);
            if (Exception is not null) return Task.FromException<ChatResponse>(Exception);
            return Task.FromResult(Response);
        }

        public IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return (Stream ?? ((_, _) => FakeStreamingChatProvider.From(new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed })))(request, cancellationToken);
        }

        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsModelAvailable = true, IsReady = true });
        public void Dispose() => Disposed = true;
    }

    private sealed class TrackedStreamingProvider : IStreamingChatProvider
    {
        public IReadOnlyList<IReadOnlyList<ChatStreamEvent>> Streams { get; init; } = [[]];
        public bool ThrowOnAcquire { get; init; }
        public bool ThrowOnDispose { get; init; }
        public int StreamCalls { get; private set; }
        public int EnumeratorDisposeCount { get; private set; }
        public bool ProviderDisposed { get; private set; }
        public List<ChatRequest> Requests { get; } = [];
        public string ProviderId => "tracked";

        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse { Content = "answer", Model = "fake", Status = ChatCompletionStatus.Completed });

        public IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
        {
            if (ThrowOnAcquire) throw new ObjectDisposedException(nameof(TrackedStreamingProvider));
            Requests.Add(request);
            var events = Streams[Math.Min(StreamCalls++, Streams.Count - 1)];
            return new TrackedEnumerable(events, this);
        }

        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsModelAvailable = true, IsReady = true });
        public void Dispose() => ProviderDisposed = true;

        private sealed class TrackedEnumerable(IReadOnlyList<ChatStreamEvent> events, TrackedStreamingProvider owner) : IAsyncEnumerable<ChatStreamEvent>
        {
            public IAsyncEnumerator<ChatStreamEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new TrackedEnumerator(events, owner);
        }

        private sealed class TrackedEnumerator(IReadOnlyList<ChatStreamEvent> events, TrackedStreamingProvider owner) : IAsyncEnumerator<ChatStreamEvent>
        {
            private int _index = -1;
            public ChatStreamEvent Current => events[_index];
            public ValueTask<bool> MoveNextAsync() => ValueTask.FromResult(++_index < events.Count);
            public ValueTask DisposeAsync()
            {
                owner.EnumeratorDisposeCount++;
                if (owner.ThrowOnDispose) throw new InvalidOperationException("stream cleanup failed");
                return ValueTask.CompletedTask;
            }
        }
    }
}
