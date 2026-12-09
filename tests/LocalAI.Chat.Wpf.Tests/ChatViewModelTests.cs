using System.Runtime.CompilerServices;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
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
        Assert.DoesNotContain(viewModel.Messages, item => item.Content.Contains("private reasoning", StringComparison.Ordinal));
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

    private sealed class FakeProvider : IStreamingChatProvider
    {
        private readonly bool _block;
        public FakeProvider(bool block = false) => _block = block;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string ProviderId => "fake";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsReady = true });
        public async IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            if (_block) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            yield return new ChatStreamDelta { Reasoning = "private reasoning" };
            yield return new ChatStreamDelta { Content = "world" };
            yield return new ChatStreamCompleted { Model = "fake", Status = ChatCompletionStatus.Completed };
        }
        public void Dispose() { }
    }
}
