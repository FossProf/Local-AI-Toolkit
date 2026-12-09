namespace LocalAI.Core.Conversation;

public enum ConversationTurnOutcome
{
    Completed,
    LengthLimited,
    FailedGeneration,
    Cancelled,
    TimedOut,
    ProviderError,
    Interrupted,
    PersistenceFailed
}
