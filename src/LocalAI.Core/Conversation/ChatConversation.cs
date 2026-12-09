using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;

namespace LocalAI.Core.Conversation;

public sealed class ChatConversation
{
    private readonly IStreamingChatProvider _provider;
    private readonly object _gate = new();
    private readonly List<ChatMessage> _history = new();
    private readonly string? _systemInstruction;
    private CancellationTokenSource? _activeTurnCts;
    private ConversationState _state = ConversationState.Idle;
    private long _turnVersion;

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

    public string? Model { get; }
    public ChatRequestOptions? RequestOptions { get; }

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

    public void Reset()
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

    public void Cancel()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            active = _activeTurnCts;
        }

        CancelSource(active);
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

        IAsyncEnumerator<ChatStreamEvent>? enumerator = null;
        var finalized = false;

        try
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

            // Release provider enumeration resources before finalizing state and publishing the terminal result.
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

            var elapsed = sw.Elapsed;

            ChatMessage? committed = null;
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
                    committed = ChatMessage.Assistant(content.ToString());
                    _history.Add(committed);
                }
            }

            FinalizeTurn(turnCts);
            finalized = true;

            var result = new ConversationTurnResult
            {
                UserMessage = userInput,
                Outcome = outcome,
                PartialContent = content.ToString(),
                PartialReasoning = reasoning.Length == 0 ? null : reasoning.ToString(),
                CommittedAssistantMessage = committed,
                Model = model,
                CompletionStatus = completionStatus,
                FinishReason = finishReason,
                Usage = usage,
                Timing = timing,
                ClientMetrics = new ConversationClientMetrics
                {
                    Elapsed = elapsed,
                    TimeToFirstContent = firstContent,
                    TimeToFirstReasoning = firstReasoning
                },
                ErrorCategory = errorCategory,
                ErrorMessage = errorMessage
            };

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
                    // Best-effort cleanup when enumeration is abandoned before the terminal result.
                }

                enumerator = null;
            }

            if (!finalized)
            {
                FinalizeTurn(turnCts);
            }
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
            // Cancellation callbacks must not break reset/cancel semantics.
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
