using LocalAI.Core.Models;
using LocalAI.Core.Context;

namespace LocalAI.Core.Conversation;

public sealed record ConversationOptions
{
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; }
    public IReadOnlyList<HostContextItem>? Context { get; init; }
    public ContextBudget? ContextBudget { get; init; }
}
