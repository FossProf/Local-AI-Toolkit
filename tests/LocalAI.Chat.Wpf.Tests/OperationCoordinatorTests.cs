using System.Runtime.CompilerServices;
using System.IO;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Chat.Wpf;
using LocalAI.Standalone;
using LocalAI.Storage;
using Xunit;

namespace LocalAI.Chat.Wpf.Tests;

public sealed class OperationCoordinatorTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "localai-coordinator-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task GenerationBlocksNavigationThroughTheSharedCoordinator()
    {
        using var coordinator = new OperationCoordinator();
        using var provider = new BlockingProvider();
        using var store = CreateStore();
        await store.InitializeAsync();
        await using var chat = await CreateChatAsync(provider, coordinator);
        var manager = CreateManager(store, coordinator, (_, _) => Task.FromResult(chat));
        await manager.InitializeAsync();
        var target = await store.CreateConversationAsync(new CreateConversationRequest { Title = "Target" });

        chat.InputText = "blocking";
        var send = chat.SendAsync();
        await provider.Started.Task;

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.OpenAsync(target.Id));

        chat.Cancel();
        await send;
        await manager.DisposeAsync();
        store.Dispose();
    }

    [Fact]
    public async Task NavigationBlocksGenerationThroughTheSharedCoordinator()
    {
        using var coordinator = new OperationCoordinator();
        using var provider = new BlockingProvider();
        using var store = CreateStore();
        await store.InitializeAsync();
        await using var chat = await CreateChatAsync(provider, coordinator);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = CreateManager(store, coordinator, async (_, lease) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(lease.Token);
            return chat;
        });
        await manager.InitializeAsync();
        var target = await store.CreateConversationAsync(new CreateConversationRequest { Title = "Target" });
        await manager.RefreshAsync();

        var navigation = manager.OpenAsync(target.Id);
        await entered.Task;
        Assert.True(coordinator.IsBusy);
        chat.InputText = "rejected";
        Assert.Throws<InvalidOperationException>(() => { _ = chat.SendAsync(); });

        release.TrySetResult();
        await navigation;
        await manager.DisposeAsync();
        store.Dispose();
    }

    [Fact]
    public async Task CompetingReplacementsAreRejectedImmediately()
    {
        using var coordinator = new OperationCoordinator();
        using var store = CreateStore();
        await store.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var chat = new ChatViewModel(new BlockingProvider(), coordinator: coordinator);
        var manager = CreateManager(store, coordinator, async (_, lease) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(lease.Token);
            return chat;
        });

        var first = manager.CreateNewAsync();
        await entered.Task;
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CreateNewAsync());
        release.TrySetResult();
        await first;
        await manager.DisposeAsync();
        store.Dispose();
    }

    [Fact]
    public async Task ShutdownDuringReplacementCancelsAndPreventsPublication()
    {
        using var coordinator = new OperationCoordinator();
        using var store = CreateStore();
        await store.InitializeAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var chat = new ChatViewModel(new BlockingProvider(), coordinator: coordinator);
        var manager = CreateManager(store, coordinator, async (_, lease) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, lease.Token);
            return chat;
        });
        await manager.InitializeAsync();
        var original = manager.SelectedConversation?.Id;

        var replacement = manager.CreateNewAsync();
        await entered.Task;
        var firstShutdown = coordinator.ShutdownAsync();
        var secondShutdown = coordinator.ShutdownAsync();
        Assert.Same(firstShutdown, secondShutdown);
        await firstShutdown;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replacement);

        Assert.Equal(original, manager.SelectedConversation?.Id);
        Assert.False(coordinator.IsBusy);
        await manager.DisposeAsync();
        store.Dispose();
    }

    [Fact]
    public async Task RepeatedShutdownSharesCompletion()
    {
        using var coordinator = new OperationCoordinator();
        var first = coordinator.ShutdownAsync();
        var second = coordinator.ShutdownAsync();
        Assert.Same(first, second);
        await Task.WhenAll(first, second);
        Assert.True(coordinator.IsAdmissionClosed);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await coordinator.EnterAsync());
    }

    [Fact]
    public async Task CancellationReleasesSharedOperationOwnership()
    {
        using var coordinator = new OperationCoordinator();
        using var cancellation = new CancellationTokenSource();
        using var lease = await coordinator.EnterAsync(cancellation.Token);
        cancellation.Cancel();
        Assert.True(lease.Token.IsCancellationRequested);
        lease.Dispose();

        using var next = await coordinator.EnterAsync();
        Assert.True(coordinator.IsBusy);
    }

    [Fact]
    public async Task FailedOperationReleasesSharedOperationOwnership()
    {
        using var coordinator = new OperationCoordinator();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using var lease = await coordinator.EnterAsync();
            throw new InvalidOperationException("controlled failure");
        });

        using var next = await coordinator.EnterAsync();
        Assert.True(coordinator.IsBusy);
    }

    [Fact]
    public async Task BorrowedLeasesRejectReleasedAndForeignOwnership()
    {
        using var coordinator = new OperationCoordinator();
        using var foreign = new OperationCoordinator();
        using var lease = await coordinator.EnterAsync();

        coordinator.ValidateLease(lease);
        Assert.Throws<InvalidOperationException>(() => foreign.ValidateLease(lease));

        lease.Dispose();
        Assert.Throws<InvalidOperationException>(() => coordinator.ValidateLease(lease));
    }

    [Fact]
    public async Task ReplacementPublishesUnderSharedOwnershipAndCleansUnpublishedChat()
    {
        using var coordinator = new OperationCoordinator();
        using var store = CreateStore();
        await store.InitializeAsync();
        await using var chat = new ChatViewModel(new BlockingProvider(), coordinator: coordinator);
        var manager = CreateManager(store, coordinator, (_, lease) =>
        {
            coordinator.ValidateLease(lease);
            return Task.FromResult(chat);
        });
        await manager.InitializeAsync();

        var publishedWhileBusy = false;
        await manager.CreateNewAndReplaceAsync(null, publish: _ => publishedWhileBusy = coordinator.IsBusy);
        Assert.True(publishedWhileBusy);
        Assert.False(coordinator.IsBusy);

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CreateNewAndReplaceAsync(null, publish: _ => throw new InvalidOperationException("publication failed")));
        Assert.False(coordinator.IsBusy);
        await manager.DisposeAsync();
        store.Dispose();
    }

    [Fact]
    public async Task CoordinatorStateNotifiesChatAndManagementOnAdmissionAndRelease()
    {
        using var coordinator = new OperationCoordinator();
        using var store = CreateStore();
        await store.InitializeAsync();
        await using var chat = new ChatViewModel(new BlockingProvider(), coordinator: coordinator);
        var manager = CreateManager(store, coordinator, (_, _) => Task.FromResult(chat));
        await manager.InitializeAsync();
        var chatNotifications = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var managerNotifications = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chatCount = 0;
        var managerCount = 0;
        chat.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(ChatViewModel.IsBusy) && ++chatCount >= 2) chatNotifications.TrySetResult(chatCount); };
        manager.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(StandaloneViewModel.IsBusy) && ++managerCount >= 2) managerNotifications.TrySetResult(managerCount); };

        using (await coordinator.EnterAsync()) { }

        await Task.WhenAll(chatNotifications.Task, managerNotifications.Task);
        await manager.DisposeAsync();
        store.Dispose();
    }

    private StandaloneViewModel CreateManager(
        SqliteConversationStore store,
        OperationCoordinator coordinator,
        Func<Guid?, OperationCoordinator.OperationLease, Task<ChatViewModel>> createChat) =>
        new(store, store, new StandaloneSettings(), createChat, (_, _) => Task.CompletedTask, coordinator: coordinator);

    private async Task<ChatViewModel> CreateChatAsync(BlockingProvider provider, OperationCoordinator coordinator)
    {
        var chat = new ChatViewModel(provider, coordinator: coordinator);
        await chat.InitializeAsync();
        return chat;
    }

    private SqliteConversationStore CreateStore()
    {
        Directory.CreateDirectory(_directory);
        return new SqliteConversationStore(new SqliteConversationStoreOptions { DatabasePath = Path.Combine(_directory, Guid.NewGuid() + ".db") });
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

    private sealed class BlockingProvider : IStreamingChatProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string ProviderId => "coordinator-test";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsReady = true });
        public async IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield break;
        }
        public void Dispose() { }
    }
}
