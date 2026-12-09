using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;

namespace LocalAI.Core.Conversation;

public sealed class ChatConversation : IDisposable
{
    private readonly IStreamingChatProvider _provider;
    private readonly object _gate = new();
    private readonly List<ChatMessage> _history = new();
    private readonly string? _systemInstruction;
    private readonly IConversationStore? _store;
    private readonly SemaphoreSlim _persistenceGate = new(1, 1);
    private readonly Guid? _conversationId;
    private CancellationTokenSource? _activeTurnCts;
    private ConversationState _state = ConversationState.Idle;
    private long _turnVersion;
    private string _title = string.Empty;

    public ChatConversation(IStreamingChatProvider provider, ConversationOptions? options = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        options ??= new ConversationOptions();
        Model = options.Model;
        RequestOptions = options.Options;
        _systemInstruction = string.IsNullOrWhiteSpace(options.SystemInstruction) ? null : options.SystemInstruction;
        if (_systemInstruction is not null)
        {
            _history.Add(ChatMessage.System(_systemInstruction));
        }
    }

    public ChatConversation(
        IStreamingChatProvider provider,
        IConversationStore store,
        ConversationRecord conversation,
        ConversationOptions? options = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(conversation);

        _store = store;
        _conversationId = conversation.Id;
        _title = conversation.Title;
        Model = options?.Model ?? conversation.Model;
        RequestOptions = options?.Options ?? conversation.RequestOptions;
        _systemInstruction = string.IsNullOrWhiteSpace(options?.SystemInstruction)
            ? (string.IsNullOrWhiteSpace(conversation.SystemInstruction) ? null : conversation.SystemInstruction)
            : options.SystemInstruction;

        if (_systemInstruction is not null)
        {
            _history.Add(ChatMessage.System(_systemInstruction));
        }

        foreach (var turn in conversation.Turns.OrderBy(turn => turn.Sequence))
        {
            _history.Add(ChatMessage.User(turn.UserMessage));
            if (!string.IsNullOrEmpty(turn.AssistantMessage))
            {
                _history.Add(ChatMessage.Assistant(turn.AssistantMessage));
            }
        }
    }

    public string? Model { get; }
    public ChatRequestOptions? RequestOptions { get; }
    public Guid? ConversationId => _conversationId;
    public bool IsPersistent => _store is not null;

    public string Title
    {
        get
        {
            lock (_gate)
            {
                return _title;
            }
        }
    }

    public ConversationState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public bool IsStreaming => State == ConversationState.Streaming;

    public IReadOnlyList<ChatMessage> History
    {
        get
        {
            lock (_gate)
            {
                return _history.ToArray();
            }
        }
    }

    public static async Task<ChatConversation> CreateAsync(
        IStreamingChatProvider provider,
        IConversationStore store,
        CreateConversationRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(store);

        await store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var conversation = await store.CreateConversationAsync(
            request ?? new CreateConversationRequest(),
            cancellationToken).ConfigureAwait(false);
        return new ChatConversation(provider, store, conversation);
    }

    public static async Task<ChatConversation> RestoreAsync(
        IStreamingChatProvider provider,
        IConversationStore store,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(store);

        await store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var conversation = await store.GetConversationAsync(conversationId, cancellationToken).ConfigureAwait(false);
        return new ChatConversation(provider, store, conversation);
    }

    public async Task RenameAsync(string title, CancellationToken cancellationToken = default)
    {
        if (_store is null || _conversationId is null)
        {
            throw new InvalidOperationException("Only persistent conversations can be renamed.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        await _persistenceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conversation = await _store.RenameConversationAsync(
                _conversationId.Value,
                title,
                cancellationToken).ConfigureAwait(false);

            lock (_gate)
            {
                _title = conversation.Title;
            }
        }
        finally
        {
            _persistenceGate.Release();
        }
    }

    public void Reset()
    {
        if (_store is not null)
        {
            throw new InvalidOperationException("Persistent conversations must be reset with ResetAsync.");
        }

        ResetInMemory();
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        if (_store is null || _conversationId is null)
        {
            Reset();
            return;
        }

        await _persistenceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CancellationTokenSource? active;
            lock (_gate)
            {
                _turnVersion++;
                active = _activeTurnCts;
            }

            CancelSource(active);
            await _store.ResetConversationAsync(_conversationId.Value, cancellationToken).ConfigureAwait(false);

            lock (_gate)
            {
                _history.Clear();
                if (_systemInstruction is not null)
                {
                    _history.Add(ChatMessage.System(_systemInstruction));
                }
            }
        }
        finally
        {
            _persistenceGate.Release();
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            active = _activeTurnCts;
        }

        CancelSource(active);
    }

    public void Dispose()
    {
        _persistenceGate.Dispose();
    }

    public async Task<ConversationTurnResult> SendAsync(string userInput, CancellationToken cancellationToken = default)
    {
        ConversationTurnResult? result = null;
        await foreach (var update in StreamAsync(userInput, cancellationToken).ConfigureAwait(false))
        {
            if (update is ConversationTurnCompleted completed)
            {
                result = completed.Result;
            }
        }

        return result ?? throw new InvalidOperationException("Conversation stream ended without a terminal result.");
    }

    public IAsyncEnumerable<ConversationStreamUpdate> StreamAsync(string userInput, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userInput);
        return StreamCoreAsync(userInput, cancellationToken);
    }

    private void ResetInMemory()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            _history.Clear();
            if (_systemInstruction is not null)
            {
                _history.Add(ChatMessage.System(_systemInstruction));
            }

            _turnVersion++;
            active = _activeTurnCts;
        }

        CancelSource(active);
    }

    private async IAsyncEnumerable<ConversationStreamUpdate> StreamCoreAsync(
        string userInput,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        CancellationTokenSource turnCts;
        long version;
        ChatRequest request;
        lock (_gate)
        {
            if (_state == ConversationState.Streaming)
            {
                throw new InvalidOperationException("A conversation turn is already in progress.");
            }

            _state = ConversationState.Streaming;
            _turnVersion++;
            version = _turnVersion;
            _history.Add(ChatMessage.User(userInput));
            turnCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeTurnCts = turnCts;
            request = new ChatRequest
            {
                Messages = _history.ToArray(),
                Model = Model,
                Options = RequestOptions
            };
        }

        var sw = Stopwatch.StartNew();
        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        TimeSpan? firstContent = null;
        TimeSpan? firstReasoning = null;
        string? model = Model;
        ChatCompletionStatus? completionStatus = null;
        string? finishReason = null;
        UsageMetrics? usage = null;
        TimingMetrics? timing = null;
        AiProviderErrorCategory? errorCategory = null;
        string? errorMessage = null;
        var outcome = ConversationTurnOutcome.ProviderError;
        Guid? persistenceTurnId = null;
        var persistenceStarted = _store is null;

        if (_store is not null && _conversationId is not null)
        {
            try
            {
                await _persistenceGate.WaitAsync(turnCts.Token).ConfigureAwait(false);
                try
                {
                    var turn = await _store.BeginTurnAsync(
                        _conversationId.Value,
                        userInput,
                        turnCts.Token).ConfigureAwait(false);
                    persistenceTurnId = turn.Id;
                }
                finally
                {
                    _persistenceGate.Release();
                }
            }
            catch (OperationCanceledException) when (turnCts.IsCancellationRequested)
            {
                outcome = ConversationTurnOutcome.Cancelled;
                errorCategory = AiProviderErrorCategory.Cancelled;
                errorMessage = "Conversation turn was cancelled before persistence.";
            }
            catch (Exception ex)
            {
                outcome = ConversationTurnOutcome.PersistenceFailed;
                errorMessage = $"Conversation persistence failed: {ex.Message}";
            }

            persistenceStarted = _store is null || persistenceTurnId.HasValue;
        }

        IAsyncEnumerator<ChatStreamEvent>? enumerator = null;
        var finalized = false;

        try
        {
            if (persistenceStarted)
            {
                try
                {
                    enumerator = _provider.StreamChatAsync(request, turnCts.Token).GetAsyncEnumerator(turnCts.Token);
                }
                catch (OperationCanceledException)
                {
                    outcome = ConversationTurnOutcome.Cancelled;
                }
                catch (AiProviderException ex)
                {
                    outcome = MapProviderError(ex);
                    errorCategory = ex.Category;
                    errorMessage = ex.Message;
                }
                catch (Exception ex)
                {
                    outcome = ConversationTurnOutcome.ProviderError;
                    errorMessage = ex.Message;
                }

                if (enumerator is not null)
                {
                    while (true)
                    {
                        ChatStreamEvent? current;
                        try
                        {
                            current = await enumerator.MoveNextAsync().ConfigureAwait(false) ? enumerator.Current : null;
                        }
                        catch (OperationCanceledException)
                        {
                            outcome = ConversationTurnOutcome.Cancelled;
                            break;
                        }
                        catch (AiProviderException ex)
                        {
                            outcome = MapProviderError(ex);
                            errorCategory = ex.Category;
                            errorMessage = ex.Message;
                            break;
                        }
                        catch (Exception ex)
                        {
                            outcome = ConversationTurnOutcome.ProviderError;
                            errorMessage = ex.Message;
                            break;
                        }

                        if (current is null)
                        {
                            outcome = ConversationTurnOutcome.ProviderError;
                            errorCategory ??= AiProviderErrorCategory.MalformedResponse;
                            errorMessage ??= "Provider stream ended before a terminal result.";
                            break;
                        }

                        if (current is ChatStreamDelta delta)
                        {
                            var hasContent = !string.IsNullOrEmpty(delta.Content);
                            var hasReasoning = !string.IsNullOrEmpty(delta.Reasoning);
                            if (!hasContent && !hasReasoning)
                            {
                                continue;
                            }

                            if (hasContent)
                            {
                                content.Append(delta.Content);
                                firstContent ??= sw.Elapsed;
                            }

                            if (hasReasoning)
                            {
                                reasoning.Append(delta.Reasoning);
                                firstReasoning ??= sw.Elapsed;
                            }

                            yield return new ConversationDelta
                            {
                                Content = hasContent ? delta.Content : null,
                                Reasoning = hasReasoning ? delta.Reasoning : null
                            };
                        }
                        else if (current is ChatStreamCompleted completed)
                        {
                            model = completed.Model;
                            completionStatus = completed.Status;
                            finishReason = completed.FinishReason;
                            usage = completed.Usage;
                            timing = completed.Timing;
                            outcome = completed.Status switch
                            {
                                ChatCompletionStatus.Completed => ConversationTurnOutcome.Completed,
                                ChatCompletionStatus.LengthLimited => ConversationTurnOutcome.LengthLimited,
                                _ => ConversationTurnOutcome.FailedGeneration
                            };
                            break;
                        }
                    }
                }

                if (enumerator is not null)
                {
                    Exception? cleanupError = null;
                    try
                    {
                        await enumerator.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        cleanupError = ex;
                    }

                    enumerator = null;

                    if (cleanupError is not null)
                    {
                        ApplyCleanupFailure(cleanupError, ref outcome, ref errorCategory, ref errorMessage);
                    }
                }
            }

            var elapsed = sw.Elapsed;
            ChatMessage? candidateAssistant = null;

            lock (_gate)
            {
                if (version != _turnVersion || turnCts.IsCancellationRequested)
                {
                    if (outcome is ConversationTurnOutcome.Completed
                        or ConversationTurnOutcome.LengthLimited
                        or ConversationTurnOutcome.FailedGeneration)
                    {
                        outcome = ConversationTurnOutcome.Cancelled;
                    }
                }
                else if (outcome == ConversationTurnOutcome.Completed && completionStatus == ChatCompletionStatus.Completed)
                {
                    candidateAssistant = ChatMessage.Assistant(content.ToString());
                    if (_store is null)
                    {
                        _history.Add(candidateAssistant);
                    }
                }
            }

            var result = CreateResult(candidateAssistant);

            if (_store is not null && persistenceTurnId.HasValue)
            {
                var persistenceSucceeded = false;
                try
                {
                    await _persistenceGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                    try
                    {
                        await _store.FinalizeTurnAsync(
                            _conversationId!.Value,
                            persistenceTurnId.Value,
                            result,
                            CancellationToken.None).ConfigureAwait(false);
                        persistenceSucceeded = true;
                    }
                    finally
                    {
                        _persistenceGate.Release();
                    }
                }
                catch (ConversationNotFoundException) when (version != _turnVersion || turnCts.IsCancellationRequested)
                {
                    persistenceSucceeded = true;
                }
                catch (Exception ex)
                {
                    outcome = ConversationTurnOutcome.PersistenceFailed;
                    candidateAssistant = null;
                    errorCategory = null;
                    errorMessage = $"Conversation persistence failed: {ex.Message}";
                    result = CreateResult(null);
                }

                if (persistenceSucceeded && candidateAssistant is not null)
                {
                    lock (_gate)
                    {
                        if (version == _turnVersion
                            && outcome == ConversationTurnOutcome.Completed)
                        {
                            _history.Add(candidateAssistant);
                        }
                    }
                }
            }

            FinalizeTurn(turnCts);
            finalized = true;

            yield return new ConversationTurnCompleted { Result = result };
        }
        finally
        {
            if (enumerator is not null)
            {
                try
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                }

                enumerator = null;
            }

            if (!finalized)
            {
                FinalizeTurn(turnCts);
            }
        }

        ConversationTurnResult CreateResult(ChatMessage? committedAssistant)
        {
            return new ConversationTurnResult
            {
                UserMessage = userInput,
                Outcome = outcome,
                PartialContent = content.ToString(),
                PartialReasoning = reasoning.Length == 0 ? null : reasoning.ToString(),
                CommittedAssistantMessage = committedAssistant,
                Model = model,
                CompletionStatus = completionStatus,
                FinishReason = finishReason,
                Usage = usage,
                Timing = timing,
                ClientMetrics = new ConversationClientMetrics
                {
                    Elapsed = sw.Elapsed,
                    TimeToFirstContent = firstContent,
                    TimeToFirstReasoning = firstReasoning
                },
                ErrorCategory = errorCategory,
                ErrorMessage = errorMessage
            };
        }
    }

    private void FinalizeTurn(CancellationTokenSource turnCts)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_activeTurnCts, turnCts))
            {
                _activeTurnCts = null;
            }

            _state = ConversationState.Idle;
        }

        try
        {
            turnCts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void CancelSource(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
        }
    }

    private static void ApplyCleanupFailure(
        Exception cleanupError,
        ref ConversationTurnOutcome outcome,
        ref AiProviderErrorCategory? errorCategory,
        ref string? errorMessage)
    {
        ConversationTurnOutcome cleanupOutcome;
        AiProviderErrorCategory? cleanupCategory;
        string cleanupMessage;

        if (cleanupError is AiProviderException providerError)
        {
            cleanupOutcome = MapProviderError(providerError);
            cleanupCategory = providerError.Category;
            cleanupMessage = providerError.Message;
        }
        else if (cleanupError is OperationCanceledException)
        {
            cleanupOutcome = ConversationTurnOutcome.Cancelled;
            cleanupCategory = AiProviderErrorCategory.Cancelled;
            cleanupMessage = "Provider stream cleanup was cancelled.";
        }
        else
        {
            cleanupOutcome = ConversationTurnOutcome.ProviderError;
            cleanupCategory = null;
            cleanupMessage = $"Provider stream cleanup failed: {cleanupError.Message}";
        }

        if (outcome is ConversationTurnOutcome.Completed or ConversationTurnOutcome.LengthLimited)
        {
            outcome = cleanupOutcome;
        }

        errorCategory ??= cleanupCategory;
        errorMessage ??= cleanupMessage;
    }

    private static ConversationTurnOutcome MapProviderError(AiProviderException ex)
    {
        return ex.Category switch
        {
            AiProviderErrorCategory.Timeout => ConversationTurnOutcome.TimedOut,
            AiProviderErrorCategory.Cancelled => ConversationTurnOutcome.Cancelled,
            _ => ConversationTurnOutcome.ProviderError
        };
    }
}
