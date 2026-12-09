using System.Runtime.CompilerServices;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using Xunit;

namespace LocalAI.Chat.Wpf.Tests;

public sealed class ChatViewModelTests
{
    [Fact]
    public async Task SendStreamsContentAndSeparatesReasoning()
    {
        using var provider = new FakeProvider();
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "hello";

        await viewModel.SendAsync();

        Assert.Equal(ChatViewState.Completed, viewModel.State);
        Assert.Equal("hello", viewModel.Messages[0].Content);
        Assert.Equal("world", viewModel.Messages[1].Content);
        Assert.Contains(viewModel.Messages, item => item.IsReasoning && item.Content == "private reasoning");
        Assert.DoesNotContain(viewModel.Messages, item => !item.IsReasoning && item.Content.Contains("private reasoning", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OverlappingSendIsRejectedByCommandState()
    {
        using var provider = new FakeProvider(block: true);
        await using var viewModel = new ChatViewModel(provider);
        await viewModel.InitializeAsync();
        viewModel.InputText = "one";
        var first = viewModel.SendAsync();
        await provider.Started.Task;
        viewModel.InputText = "two";
        Assert.False(viewModel.CanSend);
        viewModel.Cancel();
        await first;
    }

    [Fact]
    public async Task ProfileSelectionCreatesExplicitSnapshotForNextRequest()
    {
        using var provider = new FakeProvider();
        var first = Profile("First", "first-system", "first-model");
        var second = Profile("Second", "second-system", "second-model");
        await using var viewModel = new ChatViewModel(provider, profileStore: new FakeProfileStore(first, second));
        await viewModel.InitializeAsync();

        await viewModel.SelectProfileAsync(second);
        viewModel.InputText = "hello";
        await viewModel.SendAsync();

        Assert.Equal(second.Id, viewModel.SelectedProfile!.Id);
        Assert.Equal("second-model", provider.LastRequest!.Model);
        Assert.Equal("second-system", provider.LastRequest.Messages[0].Content);
    }

    private static AiProfile Profile(string name, string instruction, string model) => new()
    {
        Id = Guid.NewGuid(), Name = name, SystemInstruction = instruction, Model = model,
        CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, Revision = 1
    };

    private sealed class FakeProvider : IStreamingChatProvider
    {
        private readonly bool _block;
        public FakeProvider(bool block = false) => _block = block;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ChatRequest? LastRequest { get; private set; }
        public string ProviderId => "fake";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsReady = true });
        public async IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            Started.TrySetResult();
            if (_block) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield return new ChatStreamDelta { Reasoning = "private reasoning" };
            yield return new ChatStreamDelta { Content = "world" };
            yield return new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed };
        }
        public void Dispose() { }
    }

    private sealed class FakeProfileStore(params AiProfile[] profiles) : IAiProfileStore
    {
        public Task<IReadOnlyList<AiProfile>> ListProfilesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AiProfile>>(profiles);
        public Task<AiProfile> GetProfileAsync(Guid profileId, CancellationToken cancellationToken = default) => Task.FromResult(profiles.Single(p => p.Id == profileId));
        public Task<AiProfile> GetDefaultProfileAsync(CancellationToken cancellationToken = default) => Task.FromResult(profiles[0]);
        public Task<AiProfile> CreateProfileAsync(CreateAiProfileRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AiProfile> DuplicateProfileAsync(Guid profileId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> ExportProfilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, AiProfileImportOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiProfile>> ImportProfilesAsync(string json, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AiProfile> UpdateProfileAsync(Guid profileId, long expectedRevision, UpdateAiProfileRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetDefaultProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteProfileAsync(Guid profileId, long expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
