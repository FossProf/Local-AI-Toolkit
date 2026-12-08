using LocalAI.Core.Models;

namespace LocalAI.Core.Conversation;

public sealed record ConversationTurnResult
{
    public required string UserMessage { get; init; }
    public required ConversationTurnOutcome Outcome { get; init; }
    public string PartialContent { get; init; } = string.Empty;
    public string? PartialReasoning { get; init; }
    public ChatMessage? CommittedAssistantMessage { get; init; }
    public string? Model { get; init; }
    public ChatCompletionStatus? CompletionStatus { get; init; }
    public string? FinishReason { get; init; }
    public UsageMetrics? Usage { get; init; }
    public TimingMetrics? Timing { get; init; }
    public ConversationClientMetrics ClientMetrics { get; init; } = new();
    public AiProviderErrorCategory? ErrorCategory { get; init; }
    public string? ErrorMessage { get; init; }

    public bool IsCommitted => CommittedAssistantMessage is not null;
    public bool IsSuccess => Outcome == ConversationTurnOutcome.Completed;
}
