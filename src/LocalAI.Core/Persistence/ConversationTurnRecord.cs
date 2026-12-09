using LocalAI.Core.Conversation;
using LocalAI.Core.Models;

namespace LocalAI.Core.Persistence;

public sealed record ConversationTurnRecord
{
    public required Guid Id { get; init; }
    public required Guid ConversationId { get; init; }
    public required int Sequence { get; init; }
    public required string UserMessage { get; init; }
    public ConversationTurnOutcome? Outcome { get; init; }
    public string? AssistantMessage { get; init; }
    public string? PartialContent { get; init; }
    public string? PartialReasoning { get; init; }
    public string? Model { get; init; }
    public ChatCompletionStatus? CompletionStatus { get; init; }
    public string? FinishReason { get; init; }
    public UsageMetrics? Usage { get; init; }
    public TimingMetrics? Timing { get; init; }
    public ConversationClientMetrics? ClientMetrics { get; init; }
    public AiProviderErrorCategory? ErrorCategory { get; init; }
    public string? ErrorMessage { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }

    public bool IsFinalized => CompletedAtUtc is not null;
    public bool IsCommitted => AssistantMessage is not null;
}
