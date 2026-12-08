using LocalAI.Core.Models;

namespace LocalAI.Core.Abstractions;

public interface IChatProvider : IDisposable
{
    string ProviderId { get; }

    Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default);

    Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default);

    Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default);
}
