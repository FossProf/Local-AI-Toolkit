using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;

namespace LocalAI.Core.Tests;

internal sealed class FakeStreamingChatProvider : IStreamingChatProvider
{
    private readonly Func<ChatRequest, CancellationToken, IAsyncEnumerable<ChatStreamEvent>> _stream;

    public FakeStreamingChatProvider(Func<ChatRequest, CancellationToken, IAsyncEnumerable<ChatStreamEvent>> stream)
    {
        _stream = stream;
    }

    public int StreamCalls { get; private set; }
    public List<ChatRequest> Requests { get; } = [];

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

    public IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        StreamCalls++;
        Requests.Add(request);
        return _stream(request, cancellationToken);
    }

    public void Dispose()
    {
    }

    public static async IAsyncEnumerable<ChatStreamEvent> From(params ChatStreamEvent[] events)
    {
        foreach (var e in events)
        {
            await Task.Yield();
            yield return e;
        }
    }

    public static async IAsyncEnumerable<ChatStreamEvent> BlockAfter(ChatStreamEvent first, Task gate, CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return first;
        await gate.WaitAsync(cancellationToken);
    }
}
