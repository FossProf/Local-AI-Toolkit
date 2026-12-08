namespace LocalAI.Core.Conversation;

public sealed record ConversationClientMetrics
{
    public TimeSpan? Elapsed { get; init; }
    public TimeSpan? TimeToFirstContent { get; init; }
    public TimeSpan? TimeToFirstReasoning { get; init; }
}
