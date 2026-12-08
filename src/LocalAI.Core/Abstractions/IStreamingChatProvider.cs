using LocalAI.Core.Models;

namespace LocalAI.Core.Abstractions;

public interface IStreamingChatProvider : IChatProvider
{
    IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, CancellationToken cancellationToken = default);
}
