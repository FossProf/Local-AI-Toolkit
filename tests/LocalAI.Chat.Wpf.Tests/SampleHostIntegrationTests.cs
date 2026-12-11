using System.IO;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;
using LocalAI.Core.Headless;
using LocalAI.Chat.Wpf;
using LocalAI.SampleHost;
using LocalAI.Storage;
using Xunit;

namespace LocalAI.Chat.Wpf.Tests;

public sealed class SampleHostIntegrationTests
{
    [Fact]
    public async Task Workflow_InitializesIndependentPersistedProjectConversations()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());

        await workflow.InitializeAsync();

        Assert.Equal(2, workflow.Projects.Count);
        Assert.All(workflow.Projects, project => Assert.NotNull(project.ConversationId));
        Assert.NotNull(workflow.InspectionProfile);
        var conversations = await store.ListConversationsAsync();
        Assert.Equal(2, conversations.Count(conversation => conversation.Title.StartsWith("S12 Demo", StringComparison.Ordinal)));
    }

    [Fact]
    public void ContextFor_UsesDistinctProjectMarkers()
    {
        using var store = new SqliteConversationStore(Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db"));
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());

        var first = workflow.ContextFor(workflow.Projects[0]);
        var second = workflow.ContextFor(workflow.Projects[1]);

        Assert.Contains("PROJECT_A", first[0].Content, StringComparison.Ordinal);
        Assert.Contains("PROJECT_B", second[0].Content, StringComparison.Ordinal);
        Assert.NotEqual(first[0].Content, second[0].Content);
    }

    [Fact]
    public void ContextFor_TracksCurrentObservationRevision()
    {
        using var store = new SqliteConversationStore(Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db"));
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        var project = workflow.Projects[0];

        project.Observations = "Current observation HOST_A";

        Assert.Contains($"revision {project.ObservationRevision}", workflow.ContextFor(project)[0].Content, StringComparison.Ordinal);
        Assert.Contains("Current observation HOST_A", workflow.ContextFor(project)[0].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceEdit_InvalidatesPendingReviewAndRejectsStaleAcceptance()
    {
        using var store = new SqliteConversationStore(Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db"));
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        var project = workflow.Projects[0];
        project.PendingReview = new InspectionReviewProposal
        {
            ProjectId = project.Id,
            SourceObservationRevision = project.ObservationRevision,
            SourceObservations = project.Observations,
            ExecutionId = Guid.NewGuid(),
            Review = new InspectionReview { ReinforcementDesignation = "#5" }
        };

        project.Observations = "Edited source observation";

        Assert.Null(project.PendingReview);
        Assert.Throws<InvalidOperationException>(() => workflow.Accept(project));
    }

    [Fact]
    public async Task IdentityMapping_RestoresStableProjectAndProfileIds()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "conversations.db");
        var identityPath = Path.Combine(directory, "identity.json");
        Guid[] projectConversationIds;
        Guid profileId;
        using (var firstStore = new SqliteConversationStore(databasePath))
        using (var firstProvider = new FakeProvider())
        using (var firstCoordinator = new OperationCoordinator())
        {
            var first = new SyntheticInspectionWorkflow(firstProvider, firstStore, firstCoordinator, Defaults(), identityPath);
            await first.InitializeAsync();
            projectConversationIds = first.Projects.Select(project => project.ConversationId!.Value).ToArray();
            profileId = first.InspectionProfile!.Id;
            foreach (var id in projectConversationIds)
                Assert.Equal(profileId, (await firstStore.GetConversationAsync(id)).ProfileId);
        }

        using var secondStore = new SqliteConversationStore(databasePath);
        using var secondProvider = new FakeProvider();
        using var secondCoordinator = new OperationCoordinator();
        Assert.Contains(projectConversationIds[0].ToString(), await File.ReadAllTextAsync(identityPath), StringComparison.OrdinalIgnoreCase);
        await secondStore.InitializeAsync();
        foreach (var id in projectConversationIds)
            Assert.Equal(profileId, (await secondStore.GetConversationAsync(id)).ProfileId);
        var second = new SyntheticInspectionWorkflow(secondProvider, secondStore, secondCoordinator, Defaults(), identityPath);
        await second.InitializeAsync();

        Assert.Equal(profileId, second.InspectionProfile!.Id);
        Assert.Equal(projectConversationIds, second.Projects.Select(project => project.ConversationId!.Value));
    }

    [Fact]
    public async Task CancelledReview_ReleasesAdmissionAndAllowsRecovery()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{\"reinforcementDesignation\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true,\"deficiencies\":[],\"missingInformation\":[]}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();

        var reviewTask = workflow.ReviewAsync(workflow.Projects[0]);
        await provider.StructuredStarted.Task;
        workflow.CancelReview();
        var cancelled = await reviewTask;
        Assert.Equal(HeadlessExecutionOutcome.Cancelled, cancelled.InferenceOutcome);
        Assert.Null(workflow.Projects[0].PendingReview);
        var recovered = await workflow.ReviewAsync(workflow.Projects[0]);

        Assert.True(recovered.IsStructuredSuccess);
    }

    [Fact]
    public async Task CancelReview_ConcurrentWithCancellationSourceDisposal_IsSafe()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var reviewTask = workflow.ReviewAsync(workflow.Projects[0]);
        await provider.StructuredStarted.Task;
        provider.ReleaseStructured.TrySetResult();
        var cancellations = Enumerable.Range(0, 32).Select(_ => Task.Run(workflow.CancelReview));
        await Task.WhenAll(cancellations.Append(reviewTask));
        Assert.False(workflow.IsReviewing);
    }

    [Fact]
    public async Task NonCooperativeProviderCompletionAfterCancellation_CannotPublishProposal()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{\"reinforcementDesignation\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true,\"deficiencies\":[],\"missingInformation\":[]}", blockFirstStructured: true, nonCooperativeFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var project = workflow.Projects[0];
        var reviewTask = workflow.ReviewAsync(project);
        await provider.StructuredStarted.Task;
        workflow.CancelReview();
        provider.ReleaseStructured.TrySetResult();
        await reviewTask;
        Assert.Null(project.PendingReview);
        Assert.False(workflow.LastReviewPublication!.Published);
    }

    [Fact]
    public async Task ConcurrentSourceEditAndPublication_UsesOneRevisionSnapshot()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{\"reinforcementDesignation\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true,\"deficiencies\":[],\"missingInformation\":[]}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var project = workflow.Projects[0];
        var reviewTask = workflow.ReviewAsync(project);
        await provider.StructuredStarted.Task;
        await Task.Run(() => project.Observations = "Edited at the publication boundary.");
        provider.ReleaseStructured.TrySetResult();
        await reviewTask;
        Assert.Null(project.PendingReview);
        Assert.Contains("changed", workflow.LastReviewPublication!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectDuringActiveReview_IsRejectedAndDoesNotClearReviewState()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var project = workflow.Projects[0];
        var reviewTask = workflow.ReviewAsync(project);
        await provider.StructuredStarted.Task;
        Assert.Throws<InvalidOperationException>(() => workflow.Reject(project));
        workflow.CancelReview();
        await reviewTask;
        Assert.Null(project.PendingReview);
    }

    [Fact]
    public async Task SourceEditDuringActiveReview_PreventsProposalPublication()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{\"reinforcementDesignation\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true,\"deficiencies\":[],\"missingInformation\":[]}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();

        var project = workflow.Projects[0];
        var reviewTask = workflow.ReviewAsync(project);
        await provider.StructuredStarted.Task;
        project.Observations = "Edited while inference was active.";
        provider.ReleaseStructured.TrySetResult();
        var result = await reviewTask;

        Assert.True(result.IsStructuredSuccess);
        Assert.Null(project.PendingReview);
        Assert.False(workflow.LastReviewPublication!.Published);
        Assert.Contains("changed", workflow.LastReviewPublication.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailedReview_ClearsPriorProposalAndReportsPublicationFailure()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("not json");
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var project = workflow.Projects[0];
        project.PendingReview = new InspectionReviewProposal
        {
            ProjectId = project.Id,
            SourceObservationRevision = project.ObservationRevision,
            SourceObservations = project.Observations,
            ExecutionId = Guid.NewGuid(),
            Review = new InspectionReview { ReinforcementDesignation = "#5" }
        };

        var result = await workflow.ReviewAsync(project);

        Assert.Equal(StructuredValidationOutcome.MalformedJson, result.ValidationOutcome);
        Assert.Null(project.PendingReview);
        Assert.False(workflow.LastReviewPublication!.Published);
        Assert.False(workflow.LastReviewPublication.DeserializationSucceeded);
    }

    [Fact]
    public async Task DuplicateIdentityMappings_AreRejectedWithoutReassociation()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "conversations.db");
        var identityPath = Path.Combine(directory, "identity.json");
        var duplicateConversation = Guid.NewGuid();
        await File.WriteAllTextAsync(identityPath,
            $"{{\"profileId\":\"{Guid.NewGuid()}\",\"projectConversationIds\":{{\"5d0de2c2-07f2-4f41-a5f0-000000000012\":\"{duplicateConversation}\",\"5d0de2c2-07f2-4f41-a5f0-000000000013\":\"{duplicateConversation}\"}}}}");
        using var store = new SqliteConversationStore(databasePath);
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults(), identityPath);

        await Assert.ThrowsAsync<InvalidDataException>(() => workflow.InitializeAsync());
        Assert.Empty(await store.ListConversationsAsync());
    }

    [Fact]
    public async Task MismatchedConversationIdentity_IsRejectedBeforeSend()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();

        Assert.Throws<InvalidOperationException>(() => workflow.EnsureConversationIdentity(workflow.Projects[0], workflow.Projects[1].ConversationId));
    }

    [Fact]
    public async Task AcceptDuringActiveReview_IsRejectedAndReviewCanRecover()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{\"reinforcementDesignation\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true,\"deficiencies\":[],\"missingInformation\":[]}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var project = workflow.Projects[0];
        var reviewTask = workflow.ReviewAsync(project);
        await provider.StructuredStarted.Task;

        Assert.Throws<InvalidOperationException>(() => workflow.Accept(project));
        workflow.CancelReview();
        await reviewTask;
    }

    [Fact]
    public async Task ShutdownDuringActiveReview_CancelsReviewAndReleasesAdmission()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{}", blockFirstStructured: true);
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();
        var reviewTask = workflow.ReviewAsync(workflow.Projects[0]);
        await provider.StructuredStarted.Task;

        coordinator.CloseAdmission();
        var result = await reviewTask;

        Assert.Equal(HeadlessExecutionOutcome.Cancelled, result.InferenceOutcome);
        Assert.False(coordinator.IsBusy);
        Assert.Null(workflow.Projects[0].PendingReview);
    }

    [Fact]
    public void RejectedReview_DoesNotModifySourceObservations()
    {
        using var store = new SqliteConversationStore(Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db"));
        using var provider = new FakeProvider();
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        var project = workflow.Projects[0];
        var original = project.Observations;
        project.PendingReview = new InspectionReviewProposal
        {
            ProjectId = project.Id,
            SourceObservationRevision = project.ObservationRevision,
            SourceObservations = project.Observations,
            ExecutionId = Guid.NewGuid(),
            Review = new InspectionReview { ReinforcementDesignation = "#5" }
        };

        workflow.Reject(project);

        Assert.Equal(original, project.Observations);
        Assert.Null(project.PendingReview);
        Assert.Null(project.AcceptedReview);
    }

    [Fact]
    public async Task Review_RequiresValidatedStructuredResultBeforeAccept()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("{\"reinforcementDesignation\":\"#5\",\"spacing\":12,\"unit\":\"inches\",\"onCenter\":true,\"deficiencies\":[\"missing dowel\"],\"missingInformation\":[]}");
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();

        var result = await workflow.ReviewAsync(workflow.Projects[0]);

        Assert.True(result.IsStructuredSuccess);
        Assert.NotNull(workflow.Projects[0].PendingReview);
        workflow.Accept(workflow.Projects[0]);
        Assert.NotNull(workflow.Projects[0].AcceptedReview);
        Assert.Equal(0, provider.DisposeCount);
    }

    [Fact]
    public async Task Review_InvalidJson_IsNotPresentedAsApplicationData()
    {
        var path = Path.Combine(Path.GetTempPath(), $"localai-s12-{Guid.NewGuid():N}.db");
        using var store = new SqliteConversationStore(path);
        using var provider = new FakeProvider("not json");
        using var coordinator = new OperationCoordinator();
        var workflow = new SyntheticInspectionWorkflow(provider, store, coordinator, Defaults());
        await workflow.InitializeAsync();

        var result = await workflow.ReviewAsync(workflow.Projects[0]);

        Assert.Equal(StructuredValidationOutcome.MalformedJson, result.ValidationOutcome);
        Assert.Null(workflow.Projects[0].PendingReview);
    }

    private static ProfileResolutionDefaults Defaults() => new()
    {
        Model = "fake-model",
        Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) }
    };

    private sealed class FakeProvider : IStreamingChatProvider, IStructuredChatProvider
    {
        private readonly string _structuredContent;
        private readonly bool _blockFirstStructured;
        private int _blocked;
        private readonly bool _nonCooperativeFirstStructured;
        public FakeProvider(string structuredContent = "{}", bool blockFirstStructured = false, bool nonCooperativeFirstStructured = false)
        {
            _structuredContent = structuredContent;
            _blockFirstStructured = blockFirstStructured;
            _nonCooperativeFirstStructured = nonCooperativeFirstStructured;
        }
        public TaskCompletionSource StructuredStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseStructured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DisposeCount { get; private set; }
        public string ProviderId => "sample-test";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task<ChatResponse> SendStructuredChatAsync(StructuredChatRequest request, CancellationToken cancellationToken = default)
        {
            if (_blockFirstStructured && Interlocked.Exchange(ref _blocked, 1) == 0)
            {
                StructuredStarted.TrySetResult();
                if (_nonCooperativeFirstStructured)
                    await ReleaseStructured.Task;
                else
                {
                    await Task.WhenAny(ReleaseStructured.Task, Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken));
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            return new ChatResponse { Content = _structuredContent, Model = "fake-model", Status = ChatCompletionStatus.Completed };
        }
        public IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => Empty();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsModelAvailable = true, IsReady = true });
        public void Dispose() => DisposeCount++;
        private static async IAsyncEnumerable<ChatStreamEvent> Empty() { await Task.CompletedTask; yield break; }
    }
}
