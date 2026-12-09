using LocalAI.Core.Models;

namespace LocalAI.Core.Persistence;

public sealed record CreateConversationRequest
{
    public string? Title { get; init; }
    public string? Model { get; init; }
    public string? SystemInstruction { get; init; }
    public ChatRequestOptions? RequestOptions { get; init; }
    public Guid? ProfileId { get; init; }
    public long? ProfileRevision { get; init; }
}
