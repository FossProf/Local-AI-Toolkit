namespace LocalAI.Core.Conversation;

public abstract record ConversationStreamUpdate
{
    public abstract bool IsTerminal { get; }
}

public sealed record ConversationDelta : ConversationStreamUpdate
{
    public string? Content { get; init; }
    public string? Reasoning { get; init; }
    public override bool IsTerminal => false;
}

public sealed record ConversationTurnCompleted : ConversationStreamUpdate
{
    public required ConversationTurnResult Result { get; init; }
    public override bool IsTerminal => true;
}
