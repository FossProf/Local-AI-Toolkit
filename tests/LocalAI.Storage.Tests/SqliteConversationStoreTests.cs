using LocalAI.Core.Abstractions;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Storage;
using Xunit;

namespace LocalAI.Storage.Tests;

public sealed class SqliteConversationStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "localai-storage-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task CreateGetListRenameDelete_RoundTrips()
    {
        using var store = CreateStore();
        await store.InitializeAsync();

        var request = new CreateConversationRequest
        {
            Title = "Work notes",
            Model = "fake-model",
            SystemInstruction = "Be concise.",
            RequestOptions = new ChatRequestOptions
            {
                Temperature = 0.2,
                ContextWindow = 2048,
                MaxOutputTokens = 128,
                KeepAlive = TimeSpan.FromMinutes(5)
            }
        };

        var created = await store.CreateConversationAsync(request);

        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal("Work notes", created.Title);
        Assert.Equal("fake-model", created.Model);
        Assert.Equal("Be concise.", created.SystemInstruction);
        Assert.Equal(request.RequestOptions, created.RequestOptions);
        Assert.Empty(created.Turns);

        var fetched = await store.GetConversationAsync(created.Id);
        Assert.Equal(created.Id, fetched.Id);
        Assert.Equal(created.Title, fetched.Title);
        Assert.Equal(created.RequestOptions, fetched.RequestOptions);

        var list = await store.ListConversationsAsync();
        var summary = Assert.Single(list);
        Assert.Equal(created.Id, summary.Id);
        Assert.Equal(0, summary.TurnCount);

        var renamed = await store.RenameConversationAsync(created.Id, "Renamed");
        Assert.Equal("Renamed", renamed.Title);
        Assert.Equal("Renamed", (await store.GetConversationAsync(created.Id)).Title);

        await store.DeleteConversationAsync(created.Id);
        Assert.Empty(await store.ListConversationsAsync());
        await Assert.ThrowsAsync<ConversationNotFoundException>(
            () => store.GetConversationAsync(created.Id));
    }

    [Fact]
    public async Task BeginAndFinalizeTurn_PersistsEvidenceAndOrdering()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest { Title = "Turns" });

        var first = await store.BeginTurnAsync(conversation.Id, "first question");
        Assert.Equal(1, first.Sequence);
        Assert.False(first.IsFinalized);
        Assert.Null(first.Outcome);

        await store.FinalizeTurnAsync(
            conversation.Id,
            first.Id,
            CompletedResult("first question", "first answer"));

        var second = await store.BeginTurnAsync(conversation.Id, "second question");
        Assert.Equal(2, second.Sequence);
        await store.FinalizeTurnAsync(
            conversation.Id,
            second.Id,
            new ConversationTurnResult
            {
                UserMessage = "second question",
                Outcome = ConversationTurnOutcome.LengthLimited,
                PartialContent = "partial",
                Model = "fake-model",
                CompletionStatus = ChatCompletionStatus.LengthLimited,
                FinishReason = "length"
            });

        var fetched = await store.GetConversationAsync(conversation.Id);
        Assert.Equal(2, fetched.Turns.Count);
        Assert.Equal([1, 2], fetched.Turns.Select(turn => turn.Sequence).ToArray());
        Assert.Equal(ConversationTurnOutcome.Completed, fetched.Turns[0].Outcome);
        Assert.Equal("first answer", fetched.Turns[0].AssistantMessage);
        Assert.NotNull(fetched.Turns[0].CompletedAtUtc);
        Assert.Equal(ConversationTurnOutcome.LengthLimited, fetched.Turns[1].Outcome);
        Assert.Null(fetched.Turns[1].AssistantMessage);
        Assert.Equal("partial", fetched.Turns[1].PartialContent);

        var summary = Assert.Single(await store.ListConversationsAsync());
        Assert.Equal(2, summary.TurnCount);
    }

    [Fact]
    public async Task FailedTurn_PreservesUserAndPartialWithoutAssistant()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        var turn = await store.BeginTurnAsync(conversation.Id, "question");

        await store.FinalizeTurnAsync(
            conversation.Id,
            turn.Id,
            new ConversationTurnResult
            {
                UserMessage = "question",
                Outcome = ConversationTurnOutcome.Cancelled,
                PartialContent = "partial answer",
                PartialReasoning = "partial reasoning",
                ErrorCategory = AiProviderErrorCategory.Cancelled,
                ErrorMessage = "cancelled"
            });

        var fetched = await store.GetConversationAsync(conversation.Id);
        var persisted = Assert.Single(fetched.Turns);
        Assert.Equal("question", persisted.UserMessage);
        Assert.Equal(ConversationTurnOutcome.Cancelled, persisted.Outcome);
        Assert.Equal("partial answer", persisted.PartialContent);
        Assert.Equal("partial reasoning", persisted.PartialReasoning);
        Assert.Null(persisted.AssistantMessage);
        Assert.Equal(AiProviderErrorCategory.Cancelled, persisted.ErrorCategory);
        Assert.True(persisted.IsFinalized);
    }

    [Fact]
    public async Task ActiveTurn_IsRecoveredAsInterrupted()
    {
        var databasePath = Path.Combine(_directory, "conversations.db");
        Guid conversationId;
        using (var firstStore = new SqliteConversationStore(databasePath))
        {
            await firstStore.InitializeAsync();
            var conversation = await firstStore.CreateConversationAsync(new CreateConversationRequest());
            conversationId = conversation.Id;
            await firstStore.BeginTurnAsync(conversation.Id, "interrupted");
        }

        using var secondStore = new SqliteConversationStore(databasePath);
        await secondStore.InitializeAsync();

        var restored = await secondStore.GetConversationAsync(conversationId);
        var turn = Assert.Single(restored.Turns);
        Assert.Equal("interrupted", turn.UserMessage);
        Assert.Equal(ConversationTurnOutcome.Interrupted, turn.Outcome);
        Assert.True(turn.IsFinalized);
        Assert.Null(turn.AssistantMessage);
    }

    [Fact]
    public async Task DuplicateActiveTurn_IsRejected()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        await store.BeginTurnAsync(conversation.Id, "first");

        await Assert.ThrowsAsync<ConversationConflictException>(
            () => store.BeginTurnAsync(conversation.Id, "second"));
    }

    [Fact]
    public async Task FinalizeTwice_IsRejected()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        var turn = await store.BeginTurnAsync(conversation.Id, "question");
        await store.FinalizeTurnAsync(conversation.Id, turn.Id, CompletedResult("question", "answer"));

        await Assert.ThrowsAsync<ConversationConflictException>(
            () => store.FinalizeTurnAsync(conversation.Id, turn.Id, CompletedResult("question", "answer")));
    }

    [Fact]
    public async Task Reset_RemovesTurnsButKeepsConversationMetadata()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest
        {
            Title = "Keep me",
            SystemInstruction = "system"
        });
        var turn = await store.BeginTurnAsync(conversation.Id, "question");
        await store.FinalizeTurnAsync(conversation.Id, turn.Id, CompletedResult("question", "answer"));

        var reset = await store.ResetConversationAsync(conversation.Id);
        Assert.Equal("Keep me", reset.Title);
        Assert.Equal("system", reset.SystemInstruction);
        Assert.Empty(reset.Turns);

        var fetched = await store.GetConversationAsync(conversation.Id);
        Assert.Empty(fetched.Turns);
    }

    [Fact]
    public async Task PersistentConversation_PersistsAndRestoresHistory()
    {
        var databasePath = Path.Combine(_directory, "conversations.db");
        using var store = new SqliteConversationStore(databasePath);
        using var provider = new FakeStreamingProvider();

        using var conversation = await ChatConversation.CreateAsync(
            provider,
            store,
            new CreateConversationRequest
            {
                Title = "Persistent",
                Model = "fake-model",
                SystemInstruction = "system"
            });

        var result = await conversation.SendAsync("hello");

        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
        Assert.True(result.IsCommitted);
        Assert.Equal("hello", result.UserMessage);
        Assert.Equal("answer", result.CommittedAssistantMessage!.Content);
        Assert.Equal(3, conversation.History.Count);

        var record = await store.GetConversationAsync(conversation.ConversationId!.Value);
        Assert.Equal("Persistent", record.Title);
        var turn = Assert.Single(record.Turns);
        Assert.Equal("hello", turn.UserMessage);
        Assert.Equal("answer", turn.AssistantMessage);
        Assert.Equal(ConversationTurnOutcome.Completed, turn.Outcome);

        using var restored = await ChatConversation.RestoreAsync(provider, store, conversation.ConversationId.Value);
        Assert.Equal(conversation.ConversationId, restored.ConversationId);
        Assert.Equal("Persistent", restored.Title);
        Assert.Equal(
            [ChatRole.System, ChatRole.User, ChatRole.Assistant],
            restored.History.Select(message => message.Role).ToArray());
        Assert.Equal("system", restored.History[0].Content);
        Assert.Equal("hello", restored.History[1].Content);
        Assert.Equal("answer", restored.History[2].Content);
    }

    [Fact]
    public async Task PersistentConversation_ResetAsyncClearsPersistedTurnsAndRetainsSystemInstruction()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(
            provider,
            store,
            new CreateConversationRequest { SystemInstruction = "system" });

        await conversation.SendAsync("hello");
        await conversation.ResetAsync();

        Assert.Single(conversation.History);
        Assert.Equal(ChatRole.System, conversation.History[0].Role);
        Assert.Empty((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
    }

    [Fact]
    public async Task PersistentConversation_SyncResetIsRejected()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);

        Assert.Throws<InvalidOperationException>(conversation.Reset);
    }

    [Fact]
    public async Task PersistentConversation_CanRename()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);

        await conversation.RenameAsync("Renamed");

        Assert.Equal("Renamed", conversation.Title);
        Assert.Equal("Renamed", (await store.GetConversationAsync(conversation.ConversationId!.Value)).Title);
    }

    [Fact]
    public async Task PersistentConversation_CancelledTurnPersistsEvidenceWithoutAssistant()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider(cancelled: true);
        using var conversation = await ChatConversation.CreateAsync(provider, store);

        var result = await conversation.SendAsync("hello");

        Assert.Equal(ConversationTurnOutcome.Cancelled, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.Single(conversation.History);
        Assert.Equal("hello", conversation.History[0].Content);

        var persisted = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Cancelled, persisted.Outcome);
        Assert.Equal("hello", persisted.UserMessage);
        Assert.Null(persisted.AssistantMessage);
    }

    [Fact]
    public async Task PersistentConversation_FinalizeFailureReturnsPersistenceFailedWithoutPromotingAssistant()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new FailingFinalizeStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, failingStore);

        var result = await conversation.SendAsync("hello");

        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.Contains("persistence failed", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Single(conversation.History);
        Assert.Equal("hello", conversation.History[0].Content);

        var persisted = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Null(persisted.CompletedAtUtc);
        Assert.Null(persisted.AssistantMessage);
    }

    [Fact]
    public async Task PersistentConversation_CancelDuringFinalization_KeepsCommittedTurnConsistent()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var blockingStore = new BlockingFinalizeStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, blockingStore);

        var sendTask = conversation.SendAsync("hello");
        await blockingStore.FinalizeEntered.WaitAsync(TimeSpan.FromSeconds(5));

        conversation.Cancel();
        blockingStore.ReleaseFinalize();

        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
        Assert.True(result.IsCommitted);
        Assert.Equal(2, conversation.History.Count);
        Assert.Equal("answer", conversation.History[1].Content);

        var persisted = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Completed, persisted.Outcome);
        Assert.Equal("answer", persisted.AssistantMessage);
        Assert.NotNull(persisted.CompletedAtUtc);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private SqliteConversationStore CreateStore()
        => new(Path.Combine(_directory, "conversations.db"));

    private static ConversationTurnResult CompletedResult(string userMessage, string assistantMessage)
    {
        return new ConversationTurnResult
        {
            UserMessage = userMessage,
            Outcome = ConversationTurnOutcome.Completed,
            PartialContent = assistantMessage,
            CommittedAssistantMessage = ChatMessage.Assistant(assistantMessage),
            Model = "fake-model",
            CompletionStatus = ChatCompletionStatus.Completed,
            FinishReason = "stop",
            Usage = new UsageMetrics { PromptTokenCount = 4, CompletionTokenCount = 2 },
            Timing = new TimingMetrics { EvalDuration = TimeSpan.FromMilliseconds(5) },
            ClientMetrics = new ConversationClientMetrics { Elapsed = TimeSpan.FromMilliseconds(8) }
        };
    }

    private sealed class FailingFinalizeStore : IConversationStore, IDisposable
    {
        private readonly IConversationStore _inner;

        public FailingFinalizeStore(IConversationStore inner)
        {
            _inner = inner;
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
            => _inner.InitializeAsync(cancellationToken);

        public Task<ConversationRecord> CreateConversationAsync(
            CreateConversationRequest request,
            CancellationToken cancellationToken = default)
            => _inner.CreateConversationAsync(request, cancellationToken);

        public Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
            CancellationToken cancellationToken = default)
            => _inner.ListConversationsAsync(cancellationToken);

        public Task<ConversationRecord> GetConversationAsync(
            Guid conversationId,
            CancellationToken cancellationToken = default)
            => _inner.GetConversationAsync(conversationId, cancellationToken);

        public Task<ConversationRecord> RenameConversationAsync(
            Guid conversationId,
            string title,
            CancellationToken cancellationToken = default)
            => _inner.RenameConversationAsync(conversationId, title, cancellationToken);

        public Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
            => _inner.DeleteConversationAsync(conversationId, cancellationToken);

        public Task<ConversationRecord> ResetConversationAsync(
            Guid conversationId,
            CancellationToken cancellationToken = default)
            => _inner.ResetConversationAsync(conversationId, cancellationToken);

        public Task<ConversationTurnRecord> BeginTurnAsync(
            Guid conversationId,
            string userMessage,
            CancellationToken cancellationToken = default)
            => _inner.BeginTurnAsync(conversationId, userMessage, cancellationToken);

        public Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default)
            => throw new ConversationStoreException("Injected finalization failure.");

        public void Dispose()
        {
        }
    }

    private sealed class BlockingFinalizeStore : IConversationStore, IDisposable
    {
        private readonly IConversationStore _inner;
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingFinalizeStore(IConversationStore inner)
        {
            _inner = inner;
        }

        public Task FinalizeEntered => _entered.Task;

        public void ReleaseFinalize() => _release.TrySetResult();

        public Task InitializeAsync(CancellationToken cancellationToken = default)
            => _inner.InitializeAsync(cancellationToken);

        public Task<ConversationRecord> CreateConversationAsync(
            CreateConversationRequest request,
            CancellationToken cancellationToken = default)
            => _inner.CreateConversationAsync(request, cancellationToken);

        public Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
            CancellationToken cancellationToken = default)
            => _inner.ListConversationsAsync(cancellationToken);

        public Task<ConversationRecord> GetConversationAsync(
            Guid conversationId,
            CancellationToken cancellationToken = default)
            => _inner.GetConversationAsync(conversationId, cancellationToken);

        public Task<ConversationRecord> RenameConversationAsync(
            Guid conversationId,
            string title,
            CancellationToken cancellationToken = default)
            => _inner.RenameConversationAsync(conversationId, title, cancellationToken);

        public Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
            => _inner.DeleteConversationAsync(conversationId, cancellationToken);

        public Task<ConversationRecord> ResetConversationAsync(
            Guid conversationId,
            CancellationToken cancellationToken = default)
            => _inner.ResetConversationAsync(conversationId, cancellationToken);

        public Task<ConversationTurnRecord> BeginTurnAsync(
            Guid conversationId,
            string userMessage,
            CancellationToken cancellationToken = default)
            => _inner.BeginTurnAsync(conversationId, userMessage, cancellationToken);

        public async Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default)
        {
            _entered.TrySetResult();
            await _release.Task;
            return await _inner.FinalizeTurnAsync(conversationId, turnId, result, cancellationToken);
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeStreamingProvider : IStreamingChatProvider
    {
        private readonly bool _cancelled;

        public FakeStreamingProvider(bool cancelled = false)
        {
            _cancelled = cancelled;
        }

        public string ProviderId => "fake";

        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ModelInfo>>([new ModelInfo("fake-model")]);

        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new ProviderHealthStatus
            {
                ProviderId = ProviderId,
                IsReachable = true,
                IsModelAvailable = true,
                IsReady = true,
                Model = "fake-model",
                Endpoint = "http://127.0.0.1:1"
            });

        public IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
            => StreamCoreAsync(cancellationToken);

        public void Dispose()
        {
        }

        private async IAsyncEnumerable<ChatStreamEvent> StreamCoreAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (_cancelled)
            {
                throw new AiProviderException(AiProviderErrorCategory.Cancelled, "cancelled");
            }

            yield return new ChatStreamDelta { Content = "answer" };
            yield return new ChatStreamCompleted
            {
                Model = "fake-model",
                Status = ChatCompletionStatus.Completed,
                FinishReason = "stop",
                Usage = new UsageMetrics { PromptTokenCount = 4, CompletionTokenCount = 2 },
                Timing = new TimingMetrics { EvalDuration = TimeSpan.FromMilliseconds(5) }
            };
        }
    }
}
