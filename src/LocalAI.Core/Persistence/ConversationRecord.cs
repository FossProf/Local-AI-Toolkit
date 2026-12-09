using LocalAI.Core.Models;

namespace LocalAI.Core.Persistence;

public sealed record ConversationRecord
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public string? Model { get; init; }
    public string? SystemInstruction { get; init; }
    public ChatRequestOptions? RequestOptions { get; init; }
    public Guid? ProfileId { get; init; }
    public long? ProfileRevision { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }
    public required long Revision { get; init; }
    public IReadOnlyList<ConversationTurnRecord> Turns { get; init; } = Array.Empty<ConversationTurnRecord>();

    public bool HasActiveTurn => Turns.Any(turn => turn.CompletedAtUtc is null);
}
