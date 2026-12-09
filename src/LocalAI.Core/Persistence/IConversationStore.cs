using LocalAI.Core.Conversation;

namespace LocalAI.Core.Persistence;

public interface IConversationStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<ConversationRecord> CreateConversationAsync(
        CreateConversationRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        CancellationToken cancellationToken = default);

    Task<ConversationRecord> GetConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<ConversationRecord> RenameConversationAsync(
        Guid conversationId,
        string title,
        CancellationToken cancellationToken = default);

    Task DeleteConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<ConversationRecord> ResetConversationAsync(
        Guid conversationId,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    Task<ConversationRecord> RecoverActiveTurnAsync(
        Guid conversationId,
        long expectedRevision,
        CancellationToken cancellationToken = default,
        Guid? ownerId = null);

    Task<ConversationTurnRecord> BeginTurnAsync(
        Guid conversationId,
        string userMessage,
        long expectedRevision,
        CancellationToken cancellationToken = default,
        Guid? ownerId = null);

    Task<ConversationTurnRecord> FinalizeTurnAsync(
        Guid conversationId,
        Guid turnId,
        long expectedRevision,
        ConversationTurnResult result,
        CancellationToken cancellationToken = default,
        Guid? ownerId = null);
}
