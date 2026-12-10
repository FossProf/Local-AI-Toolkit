using LocalAI.Core.Abstractions;
using LocalAI.Core.Context;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Storage;
using Microsoft.Data.Sqlite;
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
        Assert.Equal(0, created.Revision);
        Assert.Empty(created.Turns);

        var fetched = await store.GetConversationAsync(created.Id);
        Assert.Equal(created.Id, fetched.Id);
        Assert.Equal(created.Title, fetched.Title);
        Assert.Equal(created.RequestOptions, fetched.RequestOptions);
        Assert.Equal(0, fetched.Revision);

        var list = await store.ListConversationsAsync();
        var summary = Assert.Single(list);
        Assert.Equal(created.Id, summary.Id);
        Assert.Equal(0, summary.TurnCount);

        var renamed = await store.RenameConversationAsync(created.Id, "Renamed");
        Assert.Equal("Renamed", renamed.Title);
        Assert.Equal(0, renamed.Revision);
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

        var first = await BeginTurnAsync(store, conversation.Id, "first question");
        Assert.Equal(1, first.Sequence);
        Assert.False(first.IsFinalized);
        Assert.Null(first.Outcome);

        await FinalizeTurnAsync(
            store,
            conversation.Id,
            first.Id,
            CompletedResult("first question", "first answer"));

        var second = await BeginTurnAsync(store, conversation.Id, "second question");
        Assert.Equal(2, second.Sequence);
        await FinalizeTurnAsync(
            store,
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
        Assert.Equal(4, fetched.Revision);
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
        var turn = await BeginTurnAsync(store, conversation.Id, "question");

        await FinalizeTurnAsync(
            store,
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
    public async Task CompetingStores_EnforceOwnershipAndRecoverOnlyAfterRelease()
    {
        var databasePath = Path.Combine(_directory, "conversations.db");
        Guid conversationId;
        DateTimeOffset updatedBeforeRecovery;
        using (var firstStore = new SqliteConversationStore(databasePath))
        {
            await firstStore.InitializeAsync();
            var conversation = await firstStore.CreateConversationAsync(new CreateConversationRequest());
            conversationId = conversation.Id;
            await BeginTurnAsync(firstStore, conversation.Id, "interrupted");
            updatedBeforeRecovery = (await firstStore.GetConversationAsync(conversation.Id)).UpdatedAtUtc;

            using var competingStore = new SqliteConversationStore(databasePath);
            await Assert.ThrowsAsync<ConversationOwnershipException>(() => competingStore.InitializeAsync());

            var stillActive = await firstStore.GetConversationAsync(conversationId);
            var stillActiveTurn = Assert.Single(stillActive.Turns);
            Assert.False(stillActiveTurn.IsFinalized);
        }

        using var secondStore = new SqliteConversationStore(databasePath);
        await secondStore.InitializeAsync();

        var restored = await secondStore.GetConversationAsync(conversationId);
        var turn = Assert.Single(restored.Turns);
        Assert.Equal("interrupted", turn.UserMessage);
        Assert.Equal(ConversationTurnOutcome.Interrupted, turn.Outcome);
        Assert.True(turn.IsFinalized);
        Assert.Null(turn.AssistantMessage);
        Assert.Equal(2, restored.Revision);
        Assert.True(restored.UpdatedAtUtc >= updatedBeforeRecovery);
    }

    [Fact]
    public async Task DuplicateActiveTurn_IsRejected()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        await BeginTurnAsync(store, conversation.Id, "first");

        await Assert.ThrowsAsync<ConversationConflictException>(
            () => BeginTurnAsync(store, conversation.Id, "second"));
    }

    [Fact]
    public async Task FinalizeTwice_IsRejected()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        var turn = await BeginTurnAsync(store, conversation.Id, "question");
        await FinalizeTurnAsync(store, conversation.Id, turn.Id, CompletedResult("question", "answer"));

        await Assert.ThrowsAsync<ConversationConflictException>(
            () => FinalizeTurnAsync(store, conversation.Id, turn.Id, CompletedResult("question", "answer")));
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
        var turn = await BeginTurnAsync(store, conversation.Id, "question");
        await FinalizeTurnAsync(store, conversation.Id, turn.Id, CompletedResult("question", "answer"));

        var reset = await ResetConversationAsync(store, conversation.Id);
        Assert.Equal("Keep me", reset.Title);
        Assert.Equal("system", reset.SystemInstruction);
        Assert.Empty(reset.Turns);
        Assert.Equal(3, reset.Revision);

        var fetched = await store.GetConversationAsync(conversation.Id);
        Assert.Empty(fetched.Turns);
    }

    [Fact]
    public async Task ActiveTurn_ProtectsResetAndDelete()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        await BeginTurnAsync(store, conversation.Id, "active");

        await Assert.ThrowsAsync<ConversationConflictException>(
            () => ResetConversationAsync(store, conversation.Id));
        await Assert.ThrowsAsync<ConversationConflictException>(
            () => store.DeleteConversationAsync(conversation.Id));
    }

    [Fact]
    public async Task FinalizationValidation_RejectsInvalidRecords()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        var turn = await BeginTurnAsync(store, conversation.Id, "question");
        var revision = (await store.GetConversationAsync(conversation.Id)).Revision;

        await Assert.ThrowsAsync<ConversationConflictException>(
            () => store.FinalizeTurnAsync(
                conversation.Id,
                turn.Id,
                revision,
                CompletedResult("different", "answer")));
        await Assert.ThrowsAsync<ConversationConflictException>(
            () => store.FinalizeTurnAsync(
                conversation.Id,
                turn.Id,
                revision,
                new ConversationTurnResult
                {
                    UserMessage = "question",
                    Outcome = ConversationTurnOutcome.Completed,
                    CompletionStatus = ChatCompletionStatus.Completed
                }));
        await Assert.ThrowsAsync<ConversationConflictException>(
            () => store.FinalizeTurnAsync(
                conversation.Id,
                turn.Id,
                revision,
                new ConversationTurnResult
                {
                    UserMessage = "question",
                    Outcome = ConversationTurnOutcome.Cancelled,
                    CommittedAssistantMessage = ChatMessage.Assistant("answer")
                }));

        var persisted = Assert.Single((await store.GetConversationAsync(conversation.Id)).Turns);
        Assert.False(persisted.IsFinalized);
    }

    [Fact]
    public async Task EmptyCompletedAssistantMessage_IsPreservedAndRestored()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        var created = await store.CreateConversationAsync(new CreateConversationRequest());
        var turn = await BeginTurnAsync(store, created.Id, "question");
        await FinalizeTurnAsync(store, created.Id, turn.Id, CompletedResult("question", string.Empty));

        var record = await store.GetConversationAsync(created.Id);
        var persisted = Assert.Single(record.Turns);
        Assert.True(persisted.IsCommitted);
        Assert.Equal(string.Empty, persisted.AssistantMessage);

        using var restored = await ChatConversation.RestoreAsync(provider, store, created.Id);
        Assert.Equal(2, restored.History.Count);
        Assert.Equal(ChatRole.User, restored.History[0].Role);
        Assert.Equal(ChatRole.Assistant, restored.History[1].Role);
        Assert.Equal(string.Empty, restored.History[1].Content);
    }

    [Fact]
    public async Task PersistentConversation_PersistsAndRestoresHistory()
    {
        using var store = CreateStore();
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
        Assert.Equal(2, record.Revision);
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
    public async Task InjectedContextIsNotPersistedOrReplayedAfterRestore()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);
        conversation.ReplaceContext([
            new HostContextItem { Id = Guid.NewGuid(), Source = "synthetic", Content = "HOST_ALPHA" }
        ]);

        await conversation.SendAsync("first");
        var persisted = await store.GetConversationAsync(conversation.ConversationId!.Value);
        Assert.DoesNotContain("HOST_ALPHA", string.Join("\n", persisted.Turns.Select(turn => turn.UserMessage + turn.AssistantMessage)));

        using var restored = await ChatConversation.RestoreAsync(provider, store, conversation.ConversationId.Value);
        await restored.SendAsync("second");

        Assert.DoesNotContain("HOST_ALPHA", string.Join("\n", provider.Requests[^1].Messages.Select(message => message.Content)));
        Assert.Equal(2, restored.History.Count(message => message.Role == ChatRole.User));
    }

    [Fact]
    public async Task DerivedInformationFromInjectedContextIsPersistedAndReplayed()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        using var provider = new FakeStreamingProvider(response: "Derived HOST_ALPHA");
        using var conversation = await ChatConversation.CreateAsync(provider, store, new CreateConversationRequest { Title = "Derived context" });
        var conversationId = conversation.ConversationId!.Value;
        conversation.ReplaceContext([new HostContextItem { Id = Guid.NewGuid(), Source = "synthetic", Content = "HOST_ALPHA" }]);

        await conversation.SendAsync("What marker is active?");
        var persisted = await store.GetConversationAsync(conversationId);
        Assert.Contains("Derived HOST_ALPHA", persisted.Turns.Single().AssistantMessage);

        using var restored = await ChatConversation.RestoreAsync(provider, store, conversationId);
        await restored.SendAsync("Repeat the derived marker.");
        var request = provider.Requests[^1];
        Assert.Contains(request.Messages, message => message.Role == ChatRole.Assistant && message.Content == "Derived HOST_ALPHA");
        Assert.DoesNotContain(request.Messages, message => message.Content.Contains("HOST CONTEXT", StringComparison.Ordinal));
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

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
    }

    [Fact]
    public async Task RestoredConversation_CannotRecoverAnotherInstanceLiveTurn()
    {
        using var store = CreateStore();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new FakeStreamingProvider(streamEntered: entered, streamRelease: release);
        using var owner = await ChatConversation.CreateAsync(provider, store);

        var sendTask = owner.SendAsync("live turn");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var restored = await ChatConversation.RestoreAsync(provider, store, owner.ConversationId!.Value);

        await Assert.ThrowsAsync<ConversationConflictException>(() => restored.RecoverAsync());

        release.TrySetResult();
        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task DisposalAfterAdmissionCancelsPublishedTurnAndRejectsNextOperation()
    {
        using var store = CreateStore();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new FakeStreamingProvider(streamEntered: entered, streamRelease: release);
        var conversation = await ChatConversation.CreateAsync(provider, store);

        var sendTask = conversation.SendAsync("dispose me");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        conversation.Dispose();

        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConversationTurnOutcome.Cancelled, result.Outcome);
        Assert.Throws<ObjectDisposedException>(() => conversation.StreamAsync("rejected"));

        var persisted = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Cancelled, persisted.Outcome);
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
    public async Task RestoredConversation_ExcludesCancelledTurnFromInferenceContext()
    {
        using var store = CreateStore();
        using (var cancellingProvider = new FakeStreamingProvider(cancelled: true))
        using (var conversation = await ChatConversation.CreateAsync(cancellingProvider, store))
        {
            var result = await conversation.SendAsync("RESTORED_CANCELLED_MARKER");
            Assert.Equal(ConversationTurnOutcome.Cancelled, result.Outcome);
        }

        using var provider = new FakeStreamingProvider();
        using var restored = await ChatConversation.RestoreAsync(
            provider,
            store,
            (await store.ListConversationsAsync()).Single().Id);

        var resultAfterRestore = await restored.SendAsync("RESTORED_RECOVERY_PROMPT");

        Assert.Equal(ConversationTurnOutcome.Completed, resultAfterRestore.Outcome);
        Assert.DoesNotContain(provider.Requests.Single().Messages, message => message.Content.Contains("RESTORED_CANCELLED_MARKER", StringComparison.Ordinal));
        Assert.Equal("RESTORED_RECOVERY_PROMPT", provider.Requests.Single().Messages.Single().Content);
    }

    [Fact]
    public async Task PersistentTurnEvidenceUpdatesOnFinalizeRestoreAndReset()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);

        var result = await conversation.SendAsync("evidence prompt");

        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
        var liveEvidence = Assert.Single(conversation.TurnEvidence);
        Assert.Equal("evidence prompt", liveEvidence.UserMessage);
        Assert.Equal("answer", liveEvidence.AssistantMessage);

        using var restored = await ChatConversation.RestoreAsync(provider, store, conversation.ConversationId!.Value);
        Assert.Single(restored.TurnEvidence);

        await restored.ResetAsync();
        Assert.Empty(restored.TurnEvidence);
    }

    [Fact]
    public async Task PersistentConversation_EarlyEnumerationDisposalFinalizesAbandonedTurn()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);

        var enumerator = conversation.StreamAsync("first").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        await enumerator.DisposeAsync();

        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Single(conversation.History);

        var persisted = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Cancelled, persisted.Outcome);
        Assert.Equal("answer", persisted.PartialContent);
        Assert.Null(persisted.AssistantMessage);
        Assert.True(persisted.IsFinalized);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.Equal(3, conversation.History.Count);
    }

    [Fact]
    public async Task PersistentConversation_BeginFailureDoesNotDivergeMemory()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new FailingBeginStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, failingStore);

        var result = await conversation.SendAsync("hello");

        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.Empty(conversation.History);
        Assert.Equal(0, provider.RequestCount);
        Assert.Empty((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
    }

    [Fact]
    public async Task PersistentConversation_FinalizeFailureCanBeRecoveredExplicitly()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new FailingFinalizeOnceStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, failingStore);

        var result = await conversation.SendAsync("hello");

        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.Single(conversation.History);
        var active = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.False(active.IsFinalized);
        Assert.Null(active.AssistantMessage);

        await conversation.RecoverAsync();

        var recovered = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Interrupted, recovered.Outcome);
        Assert.True(recovered.IsFinalized);

        var next = await conversation.SendAsync("next");
        Assert.Equal(ConversationTurnOutcome.Completed, next.Outcome);
        Assert.Equal(3, conversation.History.Count);
    }

    [Fact]
    public async Task NormalFinalizationFailure_RetainsFaultUntilExplicitRecovery()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new FailingFinalizeOnceStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, failingStore);

        var result = await conversation.SendAsync("faulted turn");

        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, result.Outcome);
        Assert.Equal(ConversationState.PersistenceFaulted, conversation.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => conversation.SendAsync("blocked until recovery"));
        await conversation.RecoverAsync();
        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Equal(ConversationTurnOutcome.Completed, (await conversation.SendAsync("after recovery")).Outcome);
    }

    [Fact]
    public async Task EarlyAbandonment_DualPersistenceFailureExposesFaultAndAllowsRecovery()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new FailingFinalizeAndRecoverOnceStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, failingStore);

        var enumerator = conversation.StreamAsync("abandoned").GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());

        await Assert.ThrowsAsync<ConversationPersistenceException>(() => enumerator.DisposeAsync().AsTask());

        Assert.Equal(ConversationState.PersistenceFaulted, conversation.State);
        Assert.False(string.IsNullOrWhiteSpace(conversation.PersistenceError));
        await conversation.RecoverAsync();
        Assert.Equal(ConversationState.Idle, conversation.State);

        var recovered = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Interrupted, recovered.Outcome);
        Assert.Null(recovered.AssistantMessage);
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

    [Fact]
    public async Task PersistentConversation_ResetAfterFinalizationDoesNotDowngradeCommittedResult()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var blockingStore = new BlockingFinalizeStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, blockingStore);

        var sendTask = conversation.SendAsync("hello");
        await blockingStore.FinalizeEntered.WaitAsync(TimeSpan.FromSeconds(5));

        var resetTask = conversation.ResetAsync();
        blockingStore.ReleaseFinalize();

        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        await resetTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
        Assert.True(result.IsCommitted);
        Assert.Empty(conversation.History);
        Assert.Empty((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
    }

    [Fact]
    public async Task FinalizationPublication_IsCommittedHistoryAndIdleTogether()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var blockingStore = new BlockingFinalizeStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, blockingStore);

        var sendTask = conversation.SendAsync("atomic publication");
        await blockingStore.FinalizeEntered.WaitAsync(TimeSpan.FromSeconds(5));
        blockingStore.ReleaseFinalize();

        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ConversationTurnOutcome.Completed, result.Outcome);
        Assert.Equal(ConversationState.Idle, conversation.State);
        Assert.Collection(conversation.History,
            message => Assert.Equal(ChatRole.User, message.Role),
            message =>
            {
                Assert.Equal(ChatRole.Assistant, message.Role);
                Assert.Equal("answer", message.Content);
            });
        Assert.Equal(2, (await store.GetConversationAsync(conversation.ConversationId!.Value)).Revision);
    }

    [Fact]
    public async Task DisposedDuringFaultedFinalization_ReleasesOwnerForSubsequentRecovery()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new BlockingFailingFinalizeStore(store);
        var conversation = await ChatConversation.CreateAsync(provider, failingStore);
        var conversationId = conversation.ConversationId!.Value;

        var sendTask = conversation.SendAsync("dispose during finalization");
        await failingStore.FinalizeEntered.WaitAsync(TimeSpan.FromSeconds(5));
        conversation.Dispose();
        failingStore.ReleaseFinalize();

        var result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, result.Outcome);
        Assert.Equal(ConversationState.PersistenceFaulted, conversation.State);

        using var restored = await ChatConversation.RestoreAsync(provider, store, conversationId);
        await restored.RecoverAsync();
        Assert.Equal(ConversationState.Idle, restored.State);
        Assert.Equal(ConversationTurnOutcome.Interrupted,
            Assert.Single((await store.GetConversationAsync(conversationId)).Turns).Outcome);
    }

    [Fact]
    public async Task FailedReset_PreservesMemoryAndPersistedHistory()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var failingStore = new FailingResetStore(store);
        using var conversation = await ChatConversation.CreateAsync(provider, failingStore);
        await conversation.SendAsync("retain this");
        var historyBefore = conversation.History.ToArray();
        var persistedBefore = await store.GetConversationAsync(conversation.ConversationId!.Value);

        await Assert.ThrowsAsync<ConversationStoreException>(() => conversation.ResetAsync());

        Assert.Equal(historyBefore, conversation.History);
        var persistedAfter = await store.GetConversationAsync(conversation.ConversationId!.Value);
        Assert.Equal(persistedBefore.Revision, persistedAfter.Revision);
        Assert.Equal(persistedBefore.Turns.Select(turn => turn.UserMessage), persistedAfter.Turns.Select(turn => turn.UserMessage));
    }

    [Fact]
    public async Task CancelledReset_PreservesMemoryAndPersistedHistory()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);
        await conversation.SendAsync("retain this too");
        var historyBefore = conversation.History.ToArray();
        var persistedBefore = await store.GetConversationAsync(conversation.ConversationId!.Value);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => conversation.ResetAsync(cancellation.Token));

        Assert.Equal(historyBefore, conversation.History);
        var persistedAfter = await store.GetConversationAsync(conversation.ConversationId!.Value);
        Assert.Equal(persistedBefore.Revision, persistedAfter.Revision);
        Assert.Equal(persistedBefore.Turns.Select(turn => turn.UserMessage), persistedAfter.Turns.Select(turn => turn.UserMessage));
    }

    [Fact]
    public async Task StaleRestoredInstance_CannotSubmitOutdatedHistory()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var created = await ChatConversation.CreateAsync(provider, store);
        var conversationId = created.ConversationId!.Value;

        using var first = await ChatConversation.RestoreAsync(provider, store, conversationId);
        using var stale = await ChatConversation.RestoreAsync(provider, store, conversationId);

        var firstResult = await first.SendAsync("first");
        Assert.Equal(ConversationTurnOutcome.Completed, firstResult.Outcome);

        var staleResult = await stale.SendAsync("stale");

        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, staleResult.Outcome);
        Assert.False(staleResult.IsCommitted);
        Assert.Empty(stale.History);
        Assert.Contains("revision", staleResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var persisted = await store.GetConversationAsync(conversationId);
        var turn = Assert.Single(persisted.Turns);
        Assert.Equal("first", turn.UserMessage);
    }

    [Fact]
    public async Task RealSqliteFinalizationFailure_RollsBackAndCanBeRecovered()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var conversation = await ChatConversation.CreateAsync(provider, store);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = store.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER FailFinalize
                BEFORE UPDATE ON Turns
                WHEN NEW.AssistantMessage IS NOT NULL
                BEGIN
                    SELECT RAISE(ABORT, 'forced finalize failure');
                END;
                """;
            await command.ExecuteNonQueryAsync();
        }

        var result = await conversation.SendAsync("hello");

        Assert.Equal(ConversationTurnOutcome.PersistenceFailed, result.Outcome);
        Assert.False(result.IsCommitted);
        Assert.Single(conversation.History);

        var active = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.False(active.IsFinalized);
        Assert.Null(active.Outcome);
        Assert.Null(active.AssistantMessage);
        Assert.Null(active.CompletedAtUtc);

        await conversation.RecoverAsync();

        var recovered = Assert.Single((await store.GetConversationAsync(conversation.ConversationId!.Value)).Turns);
        Assert.Equal(ConversationTurnOutcome.Interrupted, recovered.Outcome);
        Assert.True(recovered.IsFinalized);
    }

    [Fact]
    public async Task SqliteConstraintFailure_IsStorageFailure_NotConcurrencyConflict()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var conversation = await store.CreateConversationAsync(new CreateConversationRequest());
        var turn = await BeginTurnAsync(store, conversation.Id, "question");

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = store.DatabasePath,
            Pooling = false
        }.ToString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER FailConstraint
                BEFORE UPDATE ON Turns
                WHEN NEW.AssistantMessage IS NOT NULL
                BEGIN
                    SELECT RAISE(ABORT, 'forced constraint failure');
                END;
                """;
            await command.ExecuteNonQueryAsync();
        }

        var revision = (await store.GetConversationAsync(conversation.Id)).Revision;
        var exception = await Assert.ThrowsAsync<ConversationStoreException>(() => store.FinalizeTurnAsync(
            conversation.Id,
            turn.Id,
            revision,
            CompletedResult("question", "answer")));

        Assert.IsNotType<ConversationConflictException>(exception);
        var persisted = Assert.Single((await store.GetConversationAsync(conversation.Id)).Turns);
        Assert.False(persisted.IsFinalized);
    }

    [Fact]
    public async Task Conversations_AreIsolatedAndExplicitlyDeletable()
    {
        using var store = CreateStore();
        using var provider = new FakeStreamingProvider();
        using var first = await ChatConversation.CreateAsync(provider, store, new CreateConversationRequest { Title = "A" });
        using var second = await ChatConversation.CreateAsync(provider, store, new CreateConversationRequest { Title = "B" });

        await first.SendAsync("first");
        await second.SendAsync("second");

        Assert.Equal("first", first.History[0].Content);
        Assert.Equal("second", second.History[0].Content);
        Assert.Equal(2, (await store.ListConversationsAsync()).Count);

        await store.DeleteConversationAsync(second.ConversationId!.Value);

        var remaining = Assert.Single(await store.ListConversationsAsync());
        Assert.Equal(first.ConversationId, remaining.Id);
        await Assert.ThrowsAsync<ConversationNotFoundException>(
            () => store.GetConversationAsync(second.ConversationId.Value));
    }

    [Fact]
    public async Task StoreDisposal_RejectsNewOperationsAndDoesNotDeadlockInitialization()
    {
        var store = new SqliteConversationStore(Path.Combine(_directory, "dispose.db"));
        var initializeTask = Task.Run(async () =>
        {
            try
            {
                await store.InitializeAsync();
            }
            catch (ObjectDisposedException)
            {
            }
        });

        var disposeTask = Task.Run(store.Dispose);
        await Task.WhenAll(initializeTask, disposeTask).WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.InitializeAsync());
        store.Dispose();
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

    private static async Task<ConversationTurnRecord> BeginTurnAsync(
        SqliteConversationStore store,
        Guid conversationId,
        string userMessage)
    {
        var revision = (await store.GetConversationAsync(conversationId)).Revision;
        return await store.BeginTurnAsync(conversationId, userMessage, revision);
    }

    private static async Task<ConversationTurnRecord> FinalizeTurnAsync(
        SqliteConversationStore store,
        Guid conversationId,
        Guid turnId,
        ConversationTurnResult result)
    {
        var revision = (await store.GetConversationAsync(conversationId)).Revision;
        return await store.FinalizeTurnAsync(conversationId, turnId, revision, result);
    }

    private static async Task<ConversationRecord> ResetConversationAsync(
        SqliteConversationStore store,
        Guid conversationId)
    {
        var revision = (await store.GetConversationAsync(conversationId)).Revision;
        return await store.ResetConversationAsync(conversationId, revision);
    }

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

    private abstract class DelegatingStore : IConversationStore, IConversationOwnerRelease, IDisposable
    {
        protected DelegatingStore(IConversationStore inner)
        {
            Inner = inner;
        }

        protected IConversationStore Inner { get; }

        public void ReleaseConversationOwner(Guid conversationId, Guid ownerId)
        {
            if (Inner is IConversationOwnerRelease release)
            {
                release.ReleaseConversationOwner(conversationId, ownerId);
            }
        }

        public virtual Task InitializeAsync(CancellationToken cancellationToken = default)
            => Inner.InitializeAsync(cancellationToken);

        public virtual Task<ConversationRecord> CreateConversationAsync(
            CreateConversationRequest request,
            CancellationToken cancellationToken = default)
            => Inner.CreateConversationAsync(request, cancellationToken);

        public virtual Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
            CancellationToken cancellationToken = default)
            => Inner.ListConversationsAsync(cancellationToken);

        public virtual Task<ConversationRecord> GetConversationAsync(
            Guid conversationId,
            CancellationToken cancellationToken = default)
            => Inner.GetConversationAsync(conversationId, cancellationToken);

        public virtual Task<ConversationRecord> RenameConversationAsync(
            Guid conversationId,
            string title,
            CancellationToken cancellationToken = default)
            => Inner.RenameConversationAsync(conversationId, title, cancellationToken);

        public virtual Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default)
            => Inner.DeleteConversationAsync(conversationId, cancellationToken);

        public virtual Task<ConversationRecord> ResetConversationAsync(
            Guid conversationId,
            long expectedRevision,
            CancellationToken cancellationToken = default)
            => Inner.ResetConversationAsync(conversationId, expectedRevision, cancellationToken);

        public virtual Task<ConversationRecord> RecoverActiveTurnAsync(
            Guid conversationId,
            long expectedRevision,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
            => Inner.RecoverActiveTurnAsync(conversationId, expectedRevision, cancellationToken, ownerId);

        public virtual Task<ConversationTurnRecord> BeginTurnAsync(
            Guid conversationId,
            string userMessage,
            long expectedRevision,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
            => Inner.BeginTurnAsync(conversationId, userMessage, expectedRevision, cancellationToken, ownerId);

        public virtual Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            long expectedRevision,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
            => Inner.FinalizeTurnAsync(conversationId, turnId, expectedRevision, result, cancellationToken, ownerId);

        public void Dispose()
        {
        }
    }

    private sealed class FailingBeginStore : DelegatingStore
    {
        public FailingBeginStore(IConversationStore inner)
            : base(inner)
        {
        }

        public override Task<ConversationTurnRecord> BeginTurnAsync(
            Guid conversationId,
            string userMessage,
            long expectedRevision,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
            => throw new ConversationStoreException("Injected begin failure.");
    }

    private sealed class FailingFinalizeOnceStore : DelegatingStore
    {
        private int _failuresRemaining = 1;

        public FailingFinalizeOnceStore(IConversationStore inner)
            : base(inner)
        {
        }

        public override Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            long expectedRevision,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
        {
            if (Interlocked.Exchange(ref _failuresRemaining, 0) == 1)
            {
                throw new ConversationStoreException("Injected finalization failure.");
            }

            return base.FinalizeTurnAsync(conversationId, turnId, expectedRevision, result, cancellationToken, ownerId);
        }
    }

    private sealed class FailingFinalizeAndRecoverOnceStore : DelegatingStore
    {
        private int _finalizeFailuresRemaining = 1;
        private int _recoverFailuresRemaining = 1;

        public FailingFinalizeAndRecoverOnceStore(IConversationStore inner)
            : base(inner)
        {
        }

        public override Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            long expectedRevision,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
        {
            if (Interlocked.Exchange(ref _finalizeFailuresRemaining, 0) == 1)
            {
                throw new ConversationStoreException("Injected abandonment finalization failure.");
            }

            return base.FinalizeTurnAsync(conversationId, turnId, expectedRevision, result, cancellationToken, ownerId);
        }

        public override Task<ConversationRecord> RecoverActiveTurnAsync(
            Guid conversationId,
            long expectedRevision,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
        {
            if (Interlocked.Exchange(ref _recoverFailuresRemaining, 0) == 1)
            {
                throw new ConversationStoreException("Injected abandonment recovery failure.");
            }

            return base.RecoverActiveTurnAsync(conversationId, expectedRevision, cancellationToken, ownerId);
        }
    }

    private sealed class BlockingFinalizeStore : DelegatingStore
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingFinalizeStore(IConversationStore inner)
            : base(inner)
        {
        }

        public Task FinalizeEntered => _entered.Task;

        public void ReleaseFinalize() => _release.TrySetResult();

        public override async Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            long expectedRevision,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
        {
            _entered.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return await base.FinalizeTurnAsync(conversationId, turnId, expectedRevision, result, cancellationToken, ownerId);
        }
    }

    private sealed class BlockingFailingFinalizeStore : DelegatingStore
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingFailingFinalizeStore(IConversationStore inner)
            : base(inner)
        {
        }

        public Task FinalizeEntered => _entered.Task;

        public void ReleaseFinalize() => _release.TrySetResult();

        public override async Task<ConversationTurnRecord> FinalizeTurnAsync(
            Guid conversationId,
            Guid turnId,
            long expectedRevision,
            ConversationTurnResult result,
            CancellationToken cancellationToken = default,
            Guid? ownerId = null)
        {
            _entered.TrySetResult();
            await _release.Task;
            throw new ConversationStoreException("Injected finalization failure after controlled admission.");
        }
    }

    private sealed class FailingResetStore : DelegatingStore
    {
        public FailingResetStore(IConversationStore inner)
            : base(inner)
        {
        }

        public override Task<ConversationRecord> ResetConversationAsync(
            Guid conversationId,
            long expectedRevision,
            CancellationToken cancellationToken = default)
            => throw new ConversationStoreException("Injected reset failure.");
    }

    private sealed class FakeStreamingProvider : IStreamingChatProvider, IDisposable
    {
        private readonly bool _cancelled;
        private readonly string _response;
        private readonly TaskCompletionSource? _streamEntered;
        private readonly TaskCompletionSource? _streamRelease;
        private int _requestCount;

        public FakeStreamingProvider(
            bool cancelled = false,
            TaskCompletionSource? streamEntered = null,
            TaskCompletionSource? streamRelease = null,
            string response = "answer")
        {
            _cancelled = cancelled;
            _response = response;
            _streamEntered = streamEntered;
            _streamRelease = streamRelease;
        }

        public string ProviderId => "fake";
        public int RequestCount => Volatile.Read(ref _requestCount);
        public List<ChatRequest> Requests { get; } = [];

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
        {
            Interlocked.Increment(ref _requestCount);
            Requests.Add(request);
            return StreamCoreAsync(cancellationToken);
        }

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

            yield return new ChatStreamDelta { Content = _response };
            if (_streamEntered is not null && _streamRelease is not null)
            {
                _streamEntered.TrySetResult();
                await _streamRelease.Task.WaitAsync(cancellationToken);
            }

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
