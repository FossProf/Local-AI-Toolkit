using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Context;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;

namespace LocalAI.Core.Headless;

public sealed class HeadlessAiService
{
    private readonly IChatProvider _provider;
    private Exception? _lastStreamCleanupFailure;

    public HeadlessAiService(IChatProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>Gets the most recent stream cleanup failure, including failures from an abandoned consumer.</summary>
    public Exception? LastStreamCleanupFailure => Volatile.Read(ref _lastStreamCleanupFailure);

    public async Task<StructuredAiResult> ExecuteStructuredAsync(StructuredAiRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxSchemaCharacters <= 0 || request.MaxSchemaCharacters > StructuredAiLimits.DefaultMaxSchemaCharacters ||
            request.MaxResponseCharacters <= 0 || request.MaxResponseCharacters > StructuredAiLimits.DefaultMaxResponseCharacters)
            return StructuredFailure(string.Empty, null, HeadlessExecutionOutcome.Failed, StructuredValidationOutcome.InvalidRequest, "Configured structured resource limits must be positive and within the supported maximums.");
        JsonDocument? schema = null;
        try
        {
            schema = StructuredSchema.ParseAndValidate(request.SchemaJson, request.MaxSchemaCharacters);
            var snapshot = CreateSnapshot(new HeadlessAiRequest
            {
                Input = request.Input, Profile = request.Profile, Overrides = request.Overrides,
                Defaults = request.Defaults, Context = request.Context, ContextBudget = request.ContextBudget
            });
            if (_provider is not IStructuredChatProvider structuredProvider)
                return StructuredFailure(string.Empty, snapshot.Request.Model, HeadlessExecutionOutcome.Failed, StructuredValidationOutcome.UnsupportedProvider, "The configured provider does not support native structured output.");

            ChatResponse response;
            try
            {
                response = await structuredProvider.SendStructuredChatAsync(new StructuredChatRequest { Chat = snapshot.Request, Schema = schema.RootElement.Clone() }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AiProviderException or OperationCanceledException or ObjectDisposedException)
            {
                return StructuredFailure(string.Empty, snapshot.Request.Model, OutcomeForFailure(ex), StructuredValidationOutcome.NotAttempted, ex.Message, ErrorFor(ex));
            }

            if (response.Status != ChatCompletionStatus.Completed)
                return StructuredFailure(response.Content, response.Model, OutcomeFor(response.Status), StructuredValidationOutcome.NotAttempted, "Structured validation was not attempted because inference did not complete.", null, response);
            if (response.Content.Length > request.MaxResponseCharacters)
                return StructuredFailure(response.Content, response.Model, HeadlessExecutionOutcome.Completed, StructuredValidationOutcome.ResourceLimit, "Response exceeds the configured post-receipt validation character limit.", null, response);
            JsonDocument result;
            try { result = JsonDocument.Parse(response.Content); }
            catch (JsonException ex) { return StructuredFailure(response.Content, response.Model, HeadlessExecutionOutcome.Completed, StructuredValidationOutcome.MalformedJson, "The completed response is not valid JSON.", null, response, [ex.Message]); }
            using (result)
            {
                var diagnostics = StructuredSchema.Validate(result.RootElement, schema.RootElement);
                if (diagnostics.Count > 0) return StructuredFailure(response.Content, response.Model, HeadlessExecutionOutcome.Completed, StructuredValidationOutcome.SchemaViolation, "The completed JSON does not satisfy the supplied schema.", null, response, diagnostics);
                using var validatedDocument = JsonDocument.Parse(response.Content);
                return BaseResult(response) with { ValidationOutcome = StructuredValidationOutcome.Valid, ValidatedJson = validatedDocument.RootElement.Clone() };
            }
        }
        catch (StructuredSchemaException ex)
        {
            return StructuredFailure(string.Empty, null, HeadlessExecutionOutcome.Failed, ex.Outcome, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return StructuredFailure(string.Empty, null, HeadlessExecutionOutcome.Failed, StructuredValidationOutcome.InvalidRequest, ex.Message);
        }
        finally { schema?.Dispose(); }
    }

    private static StructuredAiResult BaseResult(ChatResponse response) => new()
    {
        RawResponse = response.Content, ReasoningContent = response.ReasoningContent, Model = response.Model,
        InferenceOutcome = OutcomeFor(response.Status), CompletionStatus = response.Status, Usage = response.Usage, Timing = response.Timing
    };

    private static StructuredAiResult StructuredFailure(string raw, string? model, HeadlessExecutionOutcome outcome, StructuredValidationOutcome validation, string message, AiProviderErrorCategory? category = null, ChatResponse? response = null, IReadOnlyList<string>? diagnostics = null) => new()
    {
        RawResponse = raw, Model = model ?? response?.Model, ReasoningContent = response?.ReasoningContent,
        InferenceOutcome = outcome, CompletionStatus = response?.Status, ValidationOutcome = validation,
        ErrorMessage = message, ErrorCategory = category, Usage = response?.Usage, Timing = response?.Timing,
        Diagnostics = diagnostics ?? [message]
    };

    private static HeadlessExecutionOutcome OutcomeForFailure(Exception ex) => ex switch
    {
        AiProviderException { Category: AiProviderErrorCategory.Cancelled } or OperationCanceledException => HeadlessExecutionOutcome.Cancelled,
        AiProviderException { Category: AiProviderErrorCategory.Timeout } => HeadlessExecutionOutcome.TimedOut,
        _ => HeadlessExecutionOutcome.Failed
    };

    private static AiProviderErrorCategory? ErrorFor(Exception ex) => ex switch
    {
        AiProviderException provider => provider.Category,
        OperationCanceledException => AiProviderErrorCategory.Cancelled,
        ObjectDisposedException => AiProviderErrorCategory.Disposed,
        _ => AiProviderErrorCategory.ProviderRejected
    };

    public async Task<HeadlessAiResult> ExecuteAsync(HeadlessAiRequest request, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSnapshot(request);
        try
        {
            var response = await _provider.SendChatAsync(snapshot.Request, cancellationToken).ConfigureAwait(false);
            return FromResponse(response);
        }
        catch (Exception ex) when (ex is AiProviderException or OperationCanceledException or ObjectDisposedException)
        {
            return FromFailure(ex, snapshot.Request.Model);
        }
    }

    public IAsyncEnumerable<HeadlessAiStreamUpdate> ExecuteStreamingAsync(
        HeadlessAiRequest request,
        CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSnapshot(request);
        return ExecuteStreamingCoreAsync(snapshot, cancellationToken);
    }

    private async IAsyncEnumerable<HeadlessAiStreamUpdate> ExecuteStreamingCoreAsync(
        ExecutionSnapshot snapshot,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_provider is not IStreamingChatProvider streamingProvider)
        {
            yield return new HeadlessAiCompleted
            {
                Result = new HeadlessAiResult
                {
                    Content = string.Empty,
                    Model = snapshot.Request.Model,
                    Outcome = HeadlessExecutionOutcome.Failed,
                    ErrorCategory = AiProviderErrorCategory.ProviderRejected,
                    ErrorMessage = "The configured provider does not support streaming."
                }
            };
            yield break;
        }

        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        IAsyncEnumerator<ChatStreamEvent>? enumerator = null;
        Exception? failure = null;
        HeadlessAiResult? terminal = null;
        Exception? cleanupFailure = null;
        try
        {
            try
            {
                enumerator = streamingProvider.StreamChatAsync(snapshot.Request, cancellationToken).GetAsyncEnumerator(cancellationToken);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            if (failure is null && enumerator is not null)
            {
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await enumerator.MoveNextAsync();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        break;
                    }

                    if (!hasNext)
                    {
                        failure = cancellationToken.IsCancellationRequested
                            ? new AiProviderException(AiProviderErrorCategory.Cancelled, "Headless stream cancellation was requested.")
                            : null;
                        terminal = failure is not null
                            ? null
                            : new HeadlessAiResult
                        {
                            Content = content.ToString(),
                            ReasoningContent = reasoning.Length == 0 ? null : reasoning.ToString(),
                            Model = snapshot.Request.Model,
                            Outcome = HeadlessExecutionOutcome.Failed,
                            CompletionStatus = ChatCompletionStatus.Failed,
                            ErrorCategory = AiProviderErrorCategory.MalformedResponse,
                            ErrorMessage = "The provider ended a stream without a completion event."
                        };
                        if (failure is not null) break;
                        break;
                    }

                    var update = enumerator.Current;
                    if (cancellationToken.IsCancellationRequested)
                    {
                        failure = new AiProviderException(AiProviderErrorCategory.Cancelled, "Headless stream cancellation was requested.");
                        break;
                    }

                    if (update is ChatStreamDelta delta)
                    {
                        if (!string.IsNullOrEmpty(delta.Content)) content.Append(delta.Content);
                        if (!string.IsNullOrEmpty(delta.Reasoning)) reasoning.Append(delta.Reasoning);
                        yield return new HeadlessAiDelta { Content = delta.Content, Reasoning = delta.Reasoning };
                    }
                    else if (update is ChatStreamCompleted completed)
                    {
                        terminal = FromCompleted(completed, content.ToString(), reasoning.ToString());
                        break;
                    }
                    else
                    {
                        failure = new AiProviderException(AiProviderErrorCategory.MalformedResponse, "The provider returned an unknown stream event.");
                        break;
                    }
                }
            }
        }
        finally
        {
            if (enumerator is not null)
            {
                try
                {
                    await enumerator.DisposeAsync();
                }
                catch (Exception ex)
                {
                    cleanupFailure = ex;
                    Volatile.Write(ref _lastStreamCleanupFailure, ex);
                }
            }
        }

        if (cleanupFailure is not null)
        {
            terminal = FromFailure(cleanupFailure, snapshot.Request.Model, content.ToString(), reasoning.ToString(), failure?.Message, cleanupFailure.Message);
        }
        else if (failure is not null)
        {
            terminal = FromFailure(failure, snapshot.Request.Model, content.ToString(), reasoning.ToString());
        }

        yield return new HeadlessAiCompleted { Result = terminal! };
    }

    private static ExecutionSnapshot CreateSnapshot(HeadlessAiRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Input))
        {
            throw new ArgumentException("Headless input is required.", nameof(request));
        }

        var overrides = request.Overrides ?? new ProfileResolutionOverrides();
        var resolved = request.Profile is not null
            ? AiProfileResolver.Resolve(request.Profile, overrides, request.Defaults)
            : ResolveWithoutProfile(overrides, request.Defaults);

        var context = new HostContextSnapshot(
            request.Context?.ToArray() ?? [],
            request.ContextBudget ?? new ContextBudget());
        var messages = new List<ChatMessage>(3);
        if (!string.IsNullOrWhiteSpace(resolved.SystemInstruction))
        {
            messages.Add(ChatMessage.System(resolved.SystemInstruction));
        }
        if (context.Items.Count > 0)
        {
            messages.Add(ChatMessage.User(HostContextSnapshot.Render(context.Items)));
        }
        messages.Add(ChatMessage.User(request.Input));

        return new ExecutionSnapshot(new ChatRequest
        {
            Messages = messages.ToArray(),
            Model = resolved.Model,
            Options = resolved.Options
        });
    }

    private static ResolvedAiProfile ResolveWithoutProfile(ProfileResolutionOverrides overrides, ProfileResolutionDefaults? defaults)
    {
        var defaultOptions = defaults?.Options;
        var overrideOptions = overrides.Options;
        var options = new ChatRequestOptions
        {
            Temperature = overrideOptions?.Temperature ?? defaultOptions?.Temperature,
            ContextWindow = overrideOptions?.ContextWindow ?? defaultOptions?.ContextWindow,
            MaxOutputTokens = overrideOptions?.MaxOutputTokens ?? defaultOptions?.MaxOutputTokens,
            KeepAlive = overrideOptions?.KeepAlive ?? defaultOptions?.KeepAlive
        };
        AiProfileResolver.Validate(options);
        return new ResolvedAiProfile
        {
            ProfileId = Guid.Empty,
            ProfileRevision = 0,
            SystemInstruction = AiProfileResolver.NormalizeInstruction(overrides.SystemInstruction),
            Model = AiProfileResolver.NormalizeModel(overrides.Model) ?? AiProfileResolver.NormalizeModel(defaults?.Model),
            Options = options
        };
    }

    private static HeadlessAiResult FromResponse(ChatResponse response) => new()
    {
        Content = response.Content,
        ReasoningContent = response.ReasoningContent,
        Model = response.Model,
        Outcome = OutcomeFor(response.Status),
        CompletionStatus = response.Status,
        FinishReason = response.FinishReason,
        Usage = response.Usage,
        Timing = response.Timing
    };

    private static HeadlessAiResult FromCompleted(ChatStreamCompleted completed, string content, string reasoning) => new()
    {
        Content = content,
        ReasoningContent = reasoning.Length == 0 ? null : reasoning,
        Model = completed.Model,
        Outcome = OutcomeFor(completed.Status),
        CompletionStatus = completed.Status,
        FinishReason = completed.FinishReason,
        Usage = completed.Usage,
        Timing = completed.Timing
    };

    private static HeadlessAiResult FromFailure(Exception exception, string? model, string content = "", string reasoning = "", string? primaryErrorMessage = null, string? cleanupErrorMessage = null)
    {
        var category = exception switch
        {
            AiProviderException providerException => providerException.Category,
            ObjectDisposedException => AiProviderErrorCategory.Disposed,
            OperationCanceledException => AiProviderErrorCategory.Cancelled,
            _ => AiProviderErrorCategory.ProviderRejected
        };
        var outcome = category switch
        {
            AiProviderErrorCategory.Cancelled => HeadlessExecutionOutcome.Cancelled,
            AiProviderErrorCategory.Timeout => HeadlessExecutionOutcome.TimedOut,
            _ => HeadlessExecutionOutcome.Failed
        };
        return new HeadlessAiResult
        {
            Content = content,
            ReasoningContent = reasoning.Length == 0 ? null : reasoning,
            Model = model,
            Outcome = outcome,
            CompletionStatus = ChatCompletionStatus.Failed,
            ErrorCategory = category,
            ErrorMessage = exception.Message,
            PrimaryErrorMessage = primaryErrorMessage,
            CleanupErrorMessage = cleanupErrorMessage
        };
    }

    private static HeadlessExecutionOutcome OutcomeFor(ChatCompletionStatus status) => status switch
    {
        ChatCompletionStatus.Completed => HeadlessExecutionOutcome.Completed,
        ChatCompletionStatus.LengthLimited => HeadlessExecutionOutcome.LengthLimited,
        _ => HeadlessExecutionOutcome.Failed
    };

    private sealed record ExecutionSnapshot(ChatRequest Request);
}
