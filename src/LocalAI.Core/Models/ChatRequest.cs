namespace LocalAI.Core.Models;

public sealed record ChatRequest
{
    public required IReadOnlyList<ChatMessage> Messages { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; }
}
