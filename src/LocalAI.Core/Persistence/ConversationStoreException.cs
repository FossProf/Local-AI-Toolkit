namespace LocalAI.Core.Persistence;

public class ConversationStoreException : Exception
{
    public ConversationStoreException(string message)
        : base(message)
    {
    }

    public ConversationStoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ConversationNotFoundException : ConversationStoreException
{
    public ConversationNotFoundException(string message)
        : base(message)
    {
    }

    public ConversationNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ConversationConflictException : ConversationStoreException
{
    public ConversationConflictException(string message)
        : base(message)
    {
    }

    public ConversationConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ConversationOwnershipException : ConversationStoreException
{
    public ConversationOwnershipException(string message)
        : base(message)
    {
    }

    public ConversationOwnershipException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class ConversationPersistenceException : ConversationStoreException
{
    public ConversationPersistenceException(string message, Exception finalizationFailure, Exception recoveryFailure)
        : base(message, new AggregateException(finalizationFailure, recoveryFailure))
    {
        FinalizationFailure = finalizationFailure;
        RecoveryFailure = recoveryFailure;
    }

    public Exception FinalizationFailure { get; }
    public Exception RecoveryFailure { get; }
}
