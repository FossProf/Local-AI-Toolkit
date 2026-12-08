using LocalAI.Core.Models;

namespace LocalAI.Core.Conversation;

public sealed record ConversationOptions
{
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; }
}
