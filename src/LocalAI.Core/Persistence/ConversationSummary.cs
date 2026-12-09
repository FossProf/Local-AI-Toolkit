namespace LocalAI.Core.Persistence;

public sealed record ConversationSummary
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public string? Model { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }
    public int TurnCount { get; init; }
}
