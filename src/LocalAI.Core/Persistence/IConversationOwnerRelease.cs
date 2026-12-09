namespace LocalAI.Core.Persistence;

/// <summary>Optional store hook for releasing an in-memory conversation owner after a faulted instance is disposed.</summary>
public interface IConversationOwnerRelease
{
    void ReleaseConversationOwner(Guid conversationId, Guid ownerId);
}
