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
        CancellationToken cancellationToken = default);

    Task<ConversationTurnRecord> BeginTurnAsync(
        Guid conversationId,
        string userMessage,
        CancellationToken cancellationToken = default);

    Task<ConversationTurnRecord> FinalizeTurnAsync(
        Guid conversationId,
        Guid turnId,
        ConversationTurnResult result,
        CancellationToken cancellationToken = default);
}
