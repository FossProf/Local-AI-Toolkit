using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;

namespace LocalAI.Benchmarks.Tests;

internal sealed class FakeChatProvider : IChatProvider
{
    private readonly Func<ChatRequest, CancellationToken, Task<ChatResponse>> _handler;
    public int Calls;
    public List<ChatRequest> Requests { get; } = [];

    public FakeChatProvider(Func<ChatRequest, CancellationToken, Task<ChatResponse>> handler, string providerId = "fake")
    {
        _handler = handler;
        ProviderId = providerId;
    }

    public string ProviderId { get; }

    public async Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        Calls++;
        Requests.Add(request);
        return await _handler(request, cancellationToken).ConfigureAwait(false);
    }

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
            Endpoint = "http://127.0.0.1:1",
            CheckedAtUtc = DateTimeOffset.UtcNow
        });

    public void Dispose() { }
}
