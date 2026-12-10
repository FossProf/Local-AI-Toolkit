using System.Runtime.CompilerServices;
using System.Text;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Context;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;

namespace LocalAI.Core.Headless;

public sealed class HeadlessAiService
{
    private readonly IChatProvider _provider;

    public HeadlessAiService(IChatProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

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

    public async IAsyncEnumerable<HeadlessAiStreamUpdate> ExecuteStreamingAsync(
        HeadlessAiRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSnapshot(request);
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
        try
        {
            enumerator = streamingProvider.StreamChatAsync(snapshot.Request, cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception ex) when (ex is AiProviderException or OperationCanceledException)
        {
            failure = ex;
        }

        if (failure is null && enumerator is not null)
        {
            while (true)
            {
                ChatStreamEvent? update = null;
                bool hasNext;
                try
                {
                    hasNext = await enumerator.MoveNextAsync();
                }
                catch (Exception ex) when (ex is AiProviderException or OperationCanceledException or ObjectDisposedException)
                {
                    failure = ex;
                    break;
                }

                if (!hasNext) break;
                update = enumerator.Current;
                if (update is ChatStreamDelta delta)
                {
                    if (!string.IsNullOrEmpty(delta.Content)) content.Append(delta.Content);
                    if (!string.IsNullOrEmpty(delta.Reasoning)) reasoning.Append(delta.Reasoning);
                    yield return new HeadlessAiDelta { Content = delta.Content, Reasoning = delta.Reasoning };
                }
                else if (update is ChatStreamCompleted completed)
                {
                    yield return new HeadlessAiCompleted { Result = FromCompleted(completed, content.ToString(), reasoning.ToString()) };
                    await enumerator.DisposeAsync();
                    yield break;
                }
            }
        }

        if (enumerator is not null)
        {
            await enumerator.DisposeAsync();
        }

        if (failure is null)
        {
            yield return new HeadlessAiCompleted
            {
                Result = new HeadlessAiResult
                {
                    Content = content.ToString(),
                    ReasoningContent = reasoning.Length == 0 ? null : reasoning.ToString(),
                    Model = snapshot.Request.Model,
                    Outcome = HeadlessExecutionOutcome.Failed,
                    ErrorCategory = AiProviderErrorCategory.MalformedResponse,
                    ErrorMessage = "The provider ended a stream without a completion event."
                }
            };
        }
        else
        {
            yield return new HeadlessAiCompleted { Result = FromFailure(failure, snapshot.Request.Model, content.ToString(), reasoning.ToString()) };
        }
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

    private static HeadlessAiResult FromFailure(Exception exception, string? model, string content = "", string reasoning = "")
    {
        var category = exception switch
        {
            AiProviderException providerException => providerException.Category,
            ObjectDisposedException => AiProviderErrorCategory.Disposed,
            _ => AiProviderErrorCategory.Cancelled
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
            ErrorMessage = exception.Message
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
