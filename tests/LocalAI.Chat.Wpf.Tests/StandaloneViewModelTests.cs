using System.Runtime.CompilerServices;
using System.IO;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using LocalAI.Standalone;
using LocalAI.Storage;
using Xunit;

namespace LocalAI.Chat.Wpf.Tests;

public sealed class StandaloneViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "localai-wpf-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task FailedReplacementRetainsExistingSelection()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var created = await store.CreateConversationAsync(new CreateConversationRequest { Title = "Existing", Model = "fake" });
        var settings = new StandaloneSettings();
        using var coordinator = new OperationCoordinator();
        await using var viewModel = new StandaloneViewModel(
            store, store, settings,
            (_, _) => throw new InvalidOperationException("replacement failed"),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.FromResult(created.Id), coordinator);
        await viewModel.InitializeAsync();
        viewModel.SelectedConversation = viewModel.Conversations.Single(item => item.Id == created.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.OpenAsync(created.Id));

        Assert.Equal(created.Id, viewModel.SelectedConversation!.Id);
        store.Dispose();
    }

    [Fact]
    public async Task SharedCoordinatorRejectsManagementWhileChatOwnsAdmission()
    {
        using var store = CreateStore();
        await store.InitializeAsync();
        var settings = new StandaloneSettings();
        using var coordinator = new OperationCoordinator();
        await using var viewModel = new StandaloneViewModel(
            store, store, settings,
            (_, _) => throw new NotSupportedException(),
            (_, _) => Task.CompletedTask,
            coordinator: coordinator);
        using var operation = await coordinator.EnterAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.RefreshAsync());
        Assert.True(viewModel.Conversations.Count == 0);
        store.Dispose();
    }

    private SqliteConversationStore CreateStore()
    {
        Directory.CreateDirectory(_directory);
        return new SqliteConversationStore(new SqliteConversationStoreOptions { DatabasePath = Path.Combine(_directory, "test.db") });
    }

    public void Dispose()
    {
        if (!Directory.Exists(_directory)) return;
        foreach (var file in Directory.EnumerateFiles(_directory))
        {
            try { File.Delete(file); } catch (IOException) { }
        }
        try { Directory.Delete(_directory, true); } catch (IOException) { }
    }

    private sealed class TestProvider : IStreamingChatProvider
    {
        public string ProviderId => "test";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsReady = true });
        public async IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatStreamCompleted { Model = request.Model, Status = ChatCompletionStatus.Completed };
            await Task.CompletedTask;
        }
        public void Dispose() { }
    }
}
