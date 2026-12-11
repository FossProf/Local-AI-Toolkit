using LocalAI.Core.Models;

namespace LocalAI.Core.Abstractions;

/// <summary>Optional provider capability for native structured responses.</summary>
public interface IStructuredChatProvider
{
    Task<ChatResponse> SendStructuredChatAsync(
        StructuredChatRequest request,
        CancellationToken cancellationToken = default);
}
