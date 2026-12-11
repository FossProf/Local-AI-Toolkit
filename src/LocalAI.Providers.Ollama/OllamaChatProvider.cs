using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;

namespace LocalAI.Providers.Ollama;

public sealed class OllamaChatProvider : IStreamingChatProvider, IStructuredChatProvider
{
    private readonly HttpClient _httpClient;
    private readonly OllamaOptions _options;
    private readonly SemaphoreSlim _concurrencyGate;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Action<ProviderOperationDiagnostic>? _diagnosticSink;
    private readonly object _lifecycleLock = new();
    private int _disposed;
    private int _activeOperations;
    private bool _resourcesDisposed;
    private bool _cancellationCompleted;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public OllamaChatProvider(OllamaOptions? options = null)
        : this(options, httpHandler: null, handlerOwnedByProvider: true)
    {
    }

    internal OllamaChatProvider(
        OllamaOptions? options,
        HttpMessageHandler? httpHandler,
        bool handlerOwnedByProvider = false,
        Action<ProviderOperationDiagnostic>? diagnosticSink = null)
    {
        _options = ValidateAndNormalizeOptions(options ?? OllamaOptions.Default);
        _diagnosticSink = diagnosticSink;

        if (httpHandler is not null)
        {
            if (httpHandler is HttpClientHandler h)
            {
                h.AllowAutoRedirect = false;
                h.UseProxy = false;
            }

            _httpClient = new HttpClient(httpHandler, disposeHandler: handlerOwnedByProvider);
        }
        else
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false
            };
            _httpClient = new HttpClient(handler, disposeHandler: true);
        }

        _httpClient.BaseAddress = _options.Endpoint;
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _concurrencyGate = new SemaphoreSlim(_options.MaxConcurrency, _options.MaxConcurrency);
    }

    public string ProviderId => "ollama";

    internal int ActiveOperationCount => Volatile.Read(ref _activeOperations);

    internal CancellationToken DisposalToken => _disposeCts.Token;

    internal bool ResourcesDisposed
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _resourcesDisposed;
            }
        }
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) == 1;

    public async Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
        => await SendChatCoreAsync(request, format: null, cancellationToken).ConfigureAwait(false);

    public async Task<ChatResponse> SendStructuredChatAsync(StructuredChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await SendChatCoreAsync(request.Chat, request.Schema.Clone(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<ChatResponse> SendChatCoreAsync(ChatRequest request, JsonElement? format, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        var model = ResolveModel(request.Model);
        var payload = BuildChatPayload(request, model, stream: false, format);
        var correlationId = Guid.NewGuid().ToString("N");
        const string operation = "chat";
        var sw = Stopwatch.StartNew();
        var queueSw = Stopwatch.StartNew();
        var acquired = false;

        var linked = BeginOperation(_options.InferenceTimeout, cancellationToken);
        try
        {
            await _concurrencyGate.WaitAsync(linked.Token).ConfigureAwait(false);
            acquired = true;
            queueSw.Stop();
            ThrowIfDisposed();

            using var content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
            using var response = await SendAsync(HttpMethod.Post, "api/chat", content, linked.Token).ConfigureAwait(false);
            var body = await ReadBodyAsync(response, linked.Token).ConfigureAwait(false);
            EnsureSuccess(response, body, model);

            OllamaChatResponseDto dto;
            try
            {
                dto = JsonSerializer.Deserialize<OllamaChatResponseDto>(body, JsonOptions)
                      ?? throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an empty response.");
            }
            catch (JsonException ex)
            {
                throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned a malformed response.", innerException: ex);
            }

            if (dto.Message is null || dto.Message.Content is null)
            {
                throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an incomplete response (missing message content).");
            }

            if (dto.Done is not true)
            {
                throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an incomplete response (done flag not set).");
            }

            var status = MapStatus(dto.DoneReason);
            var result = new ChatResponse
            {
                Content = dto.Message.Content,
                ReasoningContent = dto.Message.Thinking ?? dto.Message.Reasoning,
                Model = string.IsNullOrWhiteSpace(dto.Model) ? model : dto.Model,
                Status = status,
                FinishReason = dto.DoneReason,
                Usage = new UsageMetrics
                {
                    PromptTokenCount = dto.PromptEvalCount,
                    CompletionTokenCount = dto.EvalCount
                },
                Timing = new TimingMetrics
                {
                    TotalDuration = FromNanoseconds(dto.TotalDuration),
                    LoadDuration = FromNanoseconds(dto.LoadDuration),
                    PromptEvalDuration = FromNanoseconds(dto.PromptEvalDuration),
                    EvalDuration = FromNanoseconds(dto.EvalDuration)
                }
            };

            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, OutcomeFor(status), null, status);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "cancelled", AiProviderErrorCategory.Cancelled);
            throw;
        }
        catch (OperationCanceledException) when (IsDisposed)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "disposed", AiProviderErrorCategory.Disposed);
            throw CreateDisposedException();
        }
        catch (OperationCanceledException ex)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "timeout", AiProviderErrorCategory.Timeout);
            throw new AiProviderException(AiProviderErrorCategory.Timeout, $"Ollama inference deadline exceeded ({_options.InferenceTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s).", isTransient: true, innerException: ex);
        }
        catch (ObjectDisposedException ex)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "disposed", AiProviderErrorCategory.Disposed);
            throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
        }
        catch (AiProviderException ex) when (ex.Category == AiProviderErrorCategory.Disposed)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "disposed", ex.Category);
            throw;
        }
        catch (AiProviderException ex)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "error", ex.Category);
            throw;
        }
        catch (Exception)
        {
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "error", null);
            throw;
        }
        finally
        {
            if (acquired)
            {
                SafeRelease();
            }

            linked.Dispose();
            EndOperation();
        }
    }

    public IAsyncEnumerable<ChatStreamEvent> StreamChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        var model = ResolveModel(request.Model);
        return StreamCoreAsync(request, model, cancellationToken);
    }

    private async IAsyncEnumerable<ChatStreamEvent> StreamCoreAsync(ChatRequest request, string model, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var correlationId = Guid.NewGuid().ToString("N");
        const string operation = "chat-stream";
        var sw = Stopwatch.StartNew();
        var queueSw = Stopwatch.StartNew();
        var acquired = false;
        var diagnosticEmitted = false;

        void Emit(string outcome, AiProviderErrorCategory? category, ChatCompletionStatus? status = null)
        {
            if (diagnosticEmitted)
            {
                return;
            }

            diagnosticEmitted = true;
            EmitDiagnostic(correlationId, operation, model, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, outcome, category, status);
        }

        var linked = BeginOperation(_options.InferenceTimeout, cancellationToken);
        try
        {
            try
            {
                await _concurrencyGate.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Emit("cancelled", AiProviderErrorCategory.Cancelled);
                throw;
            }
            catch (OperationCanceledException) when (IsDisposed)
            {
                Emit("disposed", AiProviderErrorCategory.Disposed);
                throw CreateDisposedException();
            }
            catch (OperationCanceledException ex)
            {
                Emit("timeout", AiProviderErrorCategory.Timeout);
                throw CreateTimeoutException(ex);
            }

            acquired = true;
            queueSw.Stop();

            try
            {
                ThrowIfDisposed();
            }
            catch (AiProviderException ex)
            {
                Emit("disposed", ex.Category);
                throw;
            }

            HttpResponseMessage? response = null;
            Stream? responseStream = null;
            StreamReader? reader = null;
            try
            {
                try
                {
                    using var content = new StringContent(JsonSerializer.Serialize(BuildChatPayload(request, model, stream: true), JsonOptions), Encoding.UTF8, "application/json");
                    response = await SendAsync(HttpMethod.Post, "api/chat", content, linked.Token, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    Emit("cancelled", AiProviderErrorCategory.Cancelled);
                    throw;
                }
                catch (OperationCanceledException) when (IsDisposed)
                {
                    Emit("disposed", AiProviderErrorCategory.Disposed);
                    throw CreateDisposedException();
                }
                catch (OperationCanceledException ex)
                {
                    Emit("timeout", AiProviderErrorCategory.Timeout);
                    throw CreateTimeoutException(ex);
                }
                catch (AiProviderException ex)
                {
                    Emit(ex.Category == AiProviderErrorCategory.Disposed ? "disposed" : "error", ex.Category);
                    throw;
                }

                if (!response.IsSuccessStatusCode)
                {
                    string body;
                    try
                    {
                        body = await ReadBodyAsync(response, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        Emit("cancelled", AiProviderErrorCategory.Cancelled);
                        throw;
                    }
                    catch (OperationCanceledException) when (IsDisposed)
                    {
                        Emit("disposed", AiProviderErrorCategory.Disposed);
                        throw CreateDisposedException();
                    }
                    catch (OperationCanceledException ex)
                    {
                        Emit("timeout", AiProviderErrorCategory.Timeout);
                        throw CreateTimeoutException(ex);
                    }

                    try
                    {
                        EnsureSuccess(response, body, model);
                    }
                    catch (AiProviderException ex)
                    {
                        Emit("error", ex.Category);
                        throw;
                    }
                }

                if (response.Content is null)
                {
                    Emit("error", AiProviderErrorCategory.MalformedResponse);
                    throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an empty streaming response.");
                }

                try
                {
                    responseStream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    Emit("cancelled", AiProviderErrorCategory.Cancelled);
                    throw;
                }
                catch (OperationCanceledException) when (IsDisposed)
                {
                    Emit("disposed", AiProviderErrorCategory.Disposed);
                    throw CreateDisposedException();
                }
                catch (OperationCanceledException ex)
                {
                    Emit("timeout", AiProviderErrorCategory.Timeout);
                    throw CreateTimeoutException(ex);
                }
                catch (HttpRequestException ex)
                {
                    Emit("error", AiProviderErrorCategory.TransportFailure);
                    throw new AiProviderException(AiProviderErrorCategory.TransportFailure, "Failed to read streaming response from Ollama.", isTransient: true, innerException: ex);
                }

                reader = new StreamReader(responseStream, Encoding.UTF8);
                var finalModel = model;
                var done = false;

                while (true)
                {
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        Emit("cancelled", AiProviderErrorCategory.Cancelled);
                        throw;
                    }
                    catch (OperationCanceledException) when (IsDisposed)
                    {
                        Emit("disposed", AiProviderErrorCategory.Disposed);
                        throw CreateDisposedException();
                    }
                    catch (OperationCanceledException ex)
                    {
                        Emit("timeout", AiProviderErrorCategory.Timeout);
                        throw CreateTimeoutException(ex);
                    }
                    catch (ObjectDisposedException ex)
                    {
                        Emit("disposed", AiProviderErrorCategory.Disposed);
                        throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException)
                    {
                        Emit("error", AiProviderErrorCategory.TransportFailure);
                        throw new AiProviderException(AiProviderErrorCategory.TransportFailure, "Failed to read streaming response from Ollama.", isTransient: true, innerException: ex);
                    }

                    if (line is null)
                    {
                        break;
                    }

                    var record = line.Trim();
                    if (record.Length == 0)
                    {
                        continue;
                    }

                    OllamaChatResponseDto dto;
                    try
                    {
                        dto = JsonSerializer.Deserialize<OllamaChatResponseDto>(record, JsonOptions)
                              ?? throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an empty streaming record.");
                    }
                    catch (JsonException ex)
                    {
                        Emit("error", AiProviderErrorCategory.MalformedResponse);
                        throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned a malformed streaming record.", innerException: ex);
                    }

                    if (!string.IsNullOrWhiteSpace(dto.Error))
                    {
                        Emit("error", AiProviderErrorCategory.ProviderRejected);
                        throw new AiProviderException(AiProviderErrorCategory.ProviderRejected, $"Ollama stream reported an error: {dto.Error}", providerDetail: dto.Error);
                    }

                    if (!string.IsNullOrWhiteSpace(dto.Model))
                    {
                        finalModel = dto.Model!;
                    }

                    var contentDelta = dto.Message?.Content;
                    var reasoningDelta = dto.Message?.Thinking ?? dto.Message?.Reasoning;
                    var hasContent = !string.IsNullOrEmpty(contentDelta);
                    var hasReasoning = !string.IsNullOrEmpty(reasoningDelta);
                    if (hasContent || hasReasoning)
                    {
                        yield return new ChatStreamDelta
                        {
                            Content = hasContent ? contentDelta : null,
                            Reasoning = hasReasoning ? reasoningDelta : null
                        };
                    }

                    if (dto.Done == true)
                    {
                        var status = MapStatus(dto.DoneReason);
                        done = true;
                        Emit(OutcomeFor(status), null, status);
                        yield return new ChatStreamCompleted
                        {
                            Model = finalModel,
                            Status = status,
                            FinishReason = dto.DoneReason,
                            Usage = new UsageMetrics
                            {
                                PromptTokenCount = dto.PromptEvalCount,
                                CompletionTokenCount = dto.EvalCount
                            },
                            Timing = new TimingMetrics
                            {
                                TotalDuration = FromNanoseconds(dto.TotalDuration),
                                LoadDuration = FromNanoseconds(dto.LoadDuration),
                                PromptEvalDuration = FromNanoseconds(dto.PromptEvalDuration),
                                EvalDuration = FromNanoseconds(dto.EvalDuration)
                            }
                        };
                        break;
                    }
                }

                if (!done)
                {
                    Emit("error", AiProviderErrorCategory.MalformedResponse);
                    throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama stream ended before terminal completion.");
                }
            }
            finally
            {
                reader?.Dispose();
                responseStream?.Dispose();
                response?.Dispose();
            }
        }
        finally
        {
            if (!diagnosticEmitted)
            {
                Emit("early-exit", null);
            }

            if (acquired)
            {
                SafeRelease();
            }

            linked.Dispose();
            EndOperation();
        }
    }

    public async Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var correlationId = Guid.NewGuid().ToString("N");
        const string operation = "list-models";
        var sw = Stopwatch.StartNew();
        var queueSw = Stopwatch.StartNew();
        var acquired = false;

        var linked = BeginOperation(_options.HealthTimeout, cancellationToken);
        try
        {
            await _concurrencyGate.WaitAsync(linked.Token).ConfigureAwait(false);
            acquired = true;
            queueSw.Stop();
            ThrowIfDisposed();

            var models = await FetchModelsAsync(linked.Token).ConfigureAwait(false);
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "completed", null);
            return models;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "cancelled", AiProviderErrorCategory.Cancelled);
            throw;
        }
        catch (OperationCanceledException) when (IsDisposed)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "disposed", AiProviderErrorCategory.Disposed);
            throw CreateDisposedException();
        }
        catch (OperationCanceledException ex)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "timeout", AiProviderErrorCategory.Timeout);
            throw new AiProviderException(AiProviderErrorCategory.Timeout, $"Ollama discovery deadline exceeded ({_options.HealthTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s).", isTransient: true, innerException: ex);
        }
        catch (ObjectDisposedException ex)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "disposed", AiProviderErrorCategory.Disposed);
            throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
        }
        catch (AiProviderException ex) when (ex.Category == AiProviderErrorCategory.Disposed)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "disposed", ex.Category);
            throw;
        }
        catch (AiProviderException ex)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "error", ex.Category);
            throw;
        }
        catch (Exception)
        {
            EmitDiagnostic(correlationId, operation, null, queueSw.Elapsed.TotalMilliseconds, sw.Elapsed.TotalMilliseconds, "error", null);
            throw;
        }
        finally
        {
            if (acquired)
            {
                SafeRelease();
            }

            linked.Dispose();
            EndOperation();
        }
    }

    public async Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "Model name is required.");
        }

        var models = await ListModelsAsync(cancellationToken).ConfigureAwait(false);
        return models.Any(m => string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var sw = Stopwatch.StartNew();
        var correlationId = Guid.NewGuid().ToString("N");
        const string operation = "health";
        var acquired = false;

        var linked = BeginOperation(_options.HealthTimeout, cancellationToken);
        try
        {
            await _concurrencyGate.WaitAsync(linked.Token).ConfigureAwait(false);
            acquired = true;
            ThrowIfDisposed();

            string version;
            try
            {
                version = await FetchVersionAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ObjectDisposedException)
            {
                throw;
            }
            catch (AiProviderException ex) when (ex.Category == AiProviderErrorCategory.MalformedResponse)
            {
                EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "degraded", AiProviderErrorCategory.MalformedResponse);
                return CreateHealthStatus(
                    reachable: true,
                    modelAvailable: null,
                    ready: false,
                    version: null,
                    errorCategory: AiProviderErrorCategory.MalformedResponse,
                    message: "Ollama is reachable but returned a malformed version response; runtime identity could not be verified.",
                    latencyMs: sw.Elapsed.TotalMilliseconds);
            }
            catch (AiProviderException ex) when (ex.Category == AiProviderErrorCategory.Disposed)
            {
                throw;
            }
            catch (AiProviderException ex)
            {
                EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "unreachable", ex.Category);
                return CreateHealthStatus(
                    reachable: false,
                    modelAvailable: null,
                    ready: false,
                    version: null,
                    errorCategory: ex.Category,
                    message: ex.Message,
                    latencyMs: sw.Elapsed.TotalMilliseconds);
            }

            IReadOnlyList<ModelInfo>? models = null;
            AiProviderErrorCategory? discoveryError = null;
            try
            {
                models = await FetchModelsAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !IsDisposed)
            {
                EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "degraded", AiProviderErrorCategory.Timeout);
                return CreateHealthStatus(
                    reachable: true,
                    modelAvailable: null,
                    ready: false,
                    version: version,
                    errorCategory: AiProviderErrorCategory.Timeout,
                    message: "Ollama is reachable but model inventory discovery timed out.",
                    latencyMs: sw.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ObjectDisposedException)
            {
                throw;
            }
            catch (AiProviderException ex) when (ex.Category == AiProviderErrorCategory.Disposed)
            {
                throw;
            }
            catch (AiProviderException ex)
            {
                discoveryError = ex.Category;
            }

            if (models is null)
            {
                EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "degraded", discoveryError);
                return CreateHealthStatus(
                    reachable: true,
                    modelAvailable: null,
                    ready: false,
                    version: version,
                    errorCategory: discoveryError,
                    message: $"Ollama is reachable but model inventory could not be retrieved ({discoveryError}).",
                    latencyMs: sw.Elapsed.TotalMilliseconds);
            }

            var modelAvailable = models.Any(m => string.Equals(m.Name, _options.DefaultModel, StringComparison.OrdinalIgnoreCase));
            var errorCategory = modelAvailable ? (AiProviderErrorCategory?)null : AiProviderErrorCategory.ModelUnavailable;
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, modelAvailable ? "ready" : "degraded", errorCategory);
            return CreateHealthStatus(
                reachable: true,
                modelAvailable: modelAvailable,
                ready: modelAvailable,
                version: version,
                errorCategory: errorCategory,
                message: modelAvailable
                    ? "Provider reachable and configured model is available."
                    : $"Provider reachable but configured model '{_options.DefaultModel}' is not available.",
                latencyMs: sw.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "cancelled", AiProviderErrorCategory.Cancelled);
            throw;
        }
        catch (OperationCanceledException) when (IsDisposed)
        {
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "disposed", AiProviderErrorCategory.Disposed);
            throw CreateDisposedException();
        }
        catch (OperationCanceledException)
        {
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "unreachable", AiProviderErrorCategory.Timeout);
            return CreateHealthStatus(
                reachable: false,
                modelAvailable: null,
                ready: false,
                version: null,
                errorCategory: AiProviderErrorCategory.Timeout,
                message: $"Provider health check timed out ({_options.HealthTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s).",
                latencyMs: sw.Elapsed.TotalMilliseconds);
        }
        catch (ObjectDisposedException ex)
        {
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "disposed", AiProviderErrorCategory.Disposed);
            throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
        }
        catch (AiProviderException ex) when (ex.Category == AiProviderErrorCategory.Disposed)
        {
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "disposed", ex.Category);
            throw;
        }
        catch (AiProviderException ex)
        {
            EmitDiagnostic(correlationId, operation, _options.DefaultModel, null, sw.Elapsed.TotalMilliseconds, "unreachable", ex.Category);
            return CreateHealthStatus(
                reachable: false,
                modelAvailable: null,
                ready: false,
                version: null,
                errorCategory: ex.Category,
                message: ex.Message,
                latencyMs: sw.Elapsed.TotalMilliseconds);
        }
        finally
        {
            if (acquired)
            {
                SafeRelease();
            }

            linked.Dispose();
            EndOperation();
        }
    }

    private ProviderHealthStatus CreateHealthStatus(
        bool reachable,
        bool? modelAvailable,
        bool ready,
        string? version,
        AiProviderErrorCategory? errorCategory,
        string message,
        double latencyMs)
    {
        return new ProviderHealthStatus
        {
            ProviderId = ProviderId,
            IsReachable = reachable,
            IsModelAvailable = modelAvailable,
            IsReady = ready,
            ProviderVersion = version,
            Endpoint = _options.Endpoint.ToString(),
            Model = _options.DefaultModel,
            Message = message,
            LatencyMs = latencyMs,
            CheckedAtUtc = DateTimeOffset.UtcNow,
            ErrorCategory = errorCategory
        };
    }

    private async Task<string> FetchVersionAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/version", null, cancellationToken).ConfigureAwait(false);
        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, body, model: null);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned a malformed version response.", innerException: ex);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("version", out var v)
                && v.ValueKind == JsonValueKind.String)
            {
                var value = v.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value!;
                }
            }
        }

        throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama version response did not contain a valid version.");
    }

    private async Task<IReadOnlyList<ModelInfo>> FetchModelsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/tags", null, cancellationToken).ConfigureAwait(false);
        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, body, model: null);

        OllamaTagsResponseDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<OllamaTagsResponseDto>(body, JsonOptions)
                  ?? throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an invalid model inventory response.");
        }
        catch (JsonException ex)
        {
            throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned a malformed model inventory response.", innerException: ex);
        }

        if (dto.Models is null)
        {
            throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an invalid model inventory response (missing models list).");
        }

        var result = new List<ModelInfo>(dto.Models.Count);
        foreach (var m in dto.Models)
        {
            if (m is null || string.IsNullOrWhiteSpace(m.Name))
            {
                throw new AiProviderException(AiProviderErrorCategory.MalformedResponse, "Ollama returned an invalid model inventory entry.");
            }

            result.Add(new ModelInfo(m.Name));
        }

        return result;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        ThrowIfDisposed();
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            var response = await _httpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode))
            {
                response.Dispose();
                throw new AiProviderException(AiProviderErrorCategory.ProviderRejected, "Ollama endpoint returned a redirect, which is not allowed.", isTransient: false, httpStatusCode: (int)response.StatusCode);
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ObjectDisposedException ex)
        {
            throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            var category = ClassifyTransportFailure(ex);
            throw new AiProviderException(category, $"Failed to reach Ollama at {_options.Endpoint}.", isTransient: true, innerException: ex);
        }
        catch (InvalidOperationException ex) when (IsDisposed)
        {
            throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new AiProviderException(AiProviderErrorCategory.TransportFailure, "Ollama request could not be sent.", isTransient: true, innerException: ex);
        }
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new AiProviderException(AiProviderErrorCategory.TransportFailure, "Failed to read response from Ollama.", isTransient: true, innerException: ex);
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string body, string? model)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = TryExtractError(body);
        var status = (int)response.StatusCode;
        if (response.StatusCode == HttpStatusCode.NotFound && model is not null)
        {
            var msg = $"Ollama model '{model}' was not found.";
            if (!string.IsNullOrWhiteSpace(detail))
            {
                msg += " " + detail;
            }
            throw new AiProviderException(AiProviderErrorCategory.ModelUnavailable, msg, isTransient: false, httpStatusCode: status, providerDetail: detail);
        }

        var category = status >= 500 ? AiProviderErrorCategory.RuntimeUnavailable : AiProviderErrorCategory.ProviderRejected;
        var transient = status == 408 || status == 429 || status >= 500;
        var message = $"Ollama request failed with HTTP {status} ({response.ReasonPhrase}).";
        if (!string.IsNullOrWhiteSpace(detail))
        {
            message += " " + detail;
        }
        throw new AiProviderException(category, message, isTransient: transient, httpStatusCode: status, providerDetail: detail);
    }

    private static string? TryExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var error))
            {
                return error.ValueKind switch
                {
                    JsonValueKind.String => error.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => error.ToString(),
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    _ => error.GetRawText()
                };
            }
        }
        catch (JsonException)
        {
            // non-JSON or unexpected body; fall through to raw-body summary
        }

        var trimmed = body.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[..500];
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        return code >= 300 && code < 400;
    }

    private static AiProviderErrorCategory ClassifyTransportFailure(HttpRequestException ex)
    {
        if (ex.InnerException is System.Net.Sockets.SocketException)
        {
            return AiProviderErrorCategory.RuntimeUnavailable;
        }
        return AiProviderErrorCategory.TransportFailure;
    }

    private static void ValidateRequest(ChatRequest request)
    {
        if (request.Messages is null || request.Messages.Count == 0)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "At least one message is required.");
        }

        for (var i = 0; i < request.Messages.Count; i++)
        {
            var m = request.Messages[i];
            if (m is null)
            {
                throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, $"Message at index {i} is null.");
            }
            if (m.Content is null)
            {
                throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, $"Message content at index {i} is required.");
            }
            if (!Enum.IsDefined(m.Role))
            {
                throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, $"Message role at index {i} is invalid.");
            }
        }

        var options = request.Options;
        if (options is null)
        {
            return;
        }
        if (options.Temperature is < 0 or > 2)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "Temperature must be between 0 and 2.");
        }
        if (options.ContextWindow is <= 0)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "ContextWindow must be greater than 0.");
        }
        if (options.MaxOutputTokens is <= 0)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "MaxOutputTokens must be greater than 0.");
        }
        if (options.KeepAlive is { } ka && ka < TimeSpan.Zero)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "KeepAlive must be zero or positive.");
        }
    }

    private string ResolveModel(string? requestModel)
    {
        var model = string.IsNullOrWhiteSpace(requestModel) ? _options.DefaultModel : requestModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, "A model must be specified either in the request or in provider options.");
        }

        return model.Trim();
    }

    private Dictionary<string, object?> BuildChatPayload(ChatRequest request, string model, bool stream, JsonElement? format = null)
    {
        var options = request.Options;
        var temperature = options?.Temperature ?? _options.Defaults.Temperature ?? ChatRequestOptions.Default.Temperature;
        var contextWindow = options?.ContextWindow ?? _options.Defaults.ContextWindow ?? ChatRequestOptions.Default.ContextWindow;
        var maxOutputTokens = options?.MaxOutputTokens ?? _options.Defaults.MaxOutputTokens;
        var keepAlive = options?.KeepAlive ?? _options.Defaults.KeepAlive ?? ChatRequestOptions.Default.KeepAlive;

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["model"] = model,
            ["messages"] = request.Messages.Select(m => new Dictionary<string, object?>
            {
                ["role"] = MapRole(m.Role),
                ["content"] = m.Content
            }).ToList(),
            ["stream"] = stream,
            ["options"] = new Dictionary<string, object?>
            {
                ["temperature"] = temperature,
                ["num_ctx"] = contextWindow,
                ["num_predict"] = maxOutputTokens
            },
            ["keep_alive"] = FormatKeepAlive(keepAlive)
        };

        if (format is { } schema)
        {
            payload["format"] = schema;
        }

        return payload;
    }

    private static string FormatKeepAlive(TimeSpan? keepAlive)
    {
        var value = keepAlive ?? ChatRequestOptions.Default.KeepAlive ?? TimeSpan.FromMinutes(15);
        if (value <= TimeSpan.Zero)
        {
            return "0";
        }

        if (value.TotalSeconds % 60 == 0)
        {
            return $"{(int)value.TotalMinutes}m";
        }

        return $"{(int)Math.Ceiling(value.TotalSeconds)}s";
    }

    private static string MapRole(ChatRole role) => role switch
    {
        ChatRole.System => "system",
        ChatRole.User => "user",
        ChatRole.Assistant => "assistant",
        _ => throw new AiProviderException(AiProviderErrorCategory.InvalidRequest, $"Unsupported chat role '{role}'.")
    };

    private static ChatCompletionStatus MapStatus(string? doneReason)
    {
        if (string.Equals(doneReason, "stop", StringComparison.OrdinalIgnoreCase))
        {
            return ChatCompletionStatus.Completed;
        }

        if (string.Equals(doneReason, "length", StringComparison.OrdinalIgnoreCase))
        {
            return ChatCompletionStatus.LengthLimited;
        }

        return ChatCompletionStatus.Failed;
    }

    private static string OutcomeFor(ChatCompletionStatus status) => status switch
    {
        ChatCompletionStatus.Completed => "completed",
        ChatCompletionStatus.LengthLimited => "length-limited",
        _ => "failed"
    };

    private static TimeSpan? FromNanoseconds(long? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        return TimeSpan.FromTicks(value.Value / 100);
    }

    private static void ValidateEndpoint(Uri endpoint)
    {
        if (endpoint is null)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Ollama endpoint is required.");
        }

        if (!endpoint.IsAbsoluteUri)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Ollama endpoint must be an absolute URI.");
        }

        if (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Ollama endpoint must use HTTP or HTTPS.");
        }

        if (!string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Ollama endpoint must not contain user credentials.");
        }

        if (string.IsNullOrWhiteSpace(endpoint.Host))
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Ollama endpoint host is required.");
        }

        if (!IsLoopbackHost(endpoint.Host))
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, $"Endpoint '{endpoint}' is not allowed. Remote endpoints require explicit authorization and future security controls; only loopback endpoints are permitted.");
        }
    }

    private static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return IPAddress.IsLoopback(ip);
        }

        return false;
    }

    private static OllamaOptions ValidateAndNormalizeOptions(OllamaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateEndpoint(options.Endpoint);

        if (string.IsNullOrWhiteSpace(options.DefaultModel))
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "DefaultModel is required.");
        }
        if (options.MaxConcurrency < 1)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "MaxConcurrency must be at least 1.");
        }
        if (options.InferenceTimeout <= TimeSpan.Zero)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "InferenceTimeout must be greater than zero.");
        }
        if (options.HealthTimeout <= TimeSpan.Zero)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "HealthTimeout must be greater than zero.");
        }

        var defaults = options.Defaults ?? new OllamaOptions.ChatRequestDefaults();
        if (defaults.Temperature is < 0 or > 2)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Default temperature must be between 0 and 2.");
        }
        if (defaults.ContextWindow is <= 0)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Default ContextWindow must be greater than 0.");
        }
        if (defaults.MaxOutputTokens is <= 0)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Default MaxOutputTokens must be greater than 0.");
        }
        if (defaults.KeepAlive is { } ka && ka < TimeSpan.Zero)
        {
            throw new AiProviderException(AiProviderErrorCategory.InvalidConfiguration, "Default KeepAlive must be zero or positive.");
        }

        return options with { DefaultModel = options.DefaultModel.Trim(), Defaults = defaults };
    }

    public static OllamaOptions Validate(OllamaOptions options) => ValidateAndNormalizeOptions(options);

    private CancellationTokenSource BeginOperation(TimeSpan timeout, CancellationToken callerToken)
    {
        lock (_lifecycleLock)
        {
            if (_disposed == 1)
            {
                throw CreateDisposedException();
            }

            _activeOperations++;
        }

        try
        {
            var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _disposeCts.Token);
            linked.CancelAfter(timeout);
            return linked;
        }
        catch (ObjectDisposedException ex)
        {
            EndOperation();
            throw new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: ex);
        }
        catch
        {
            EndOperation();
            throw;
        }
    }

    private void EndOperation()
    {
        bool disposeResources = false;
        lock (_lifecycleLock)
        {
            _activeOperations--;
            if (_disposed == 1 && _activeOperations <= 0 && _cancellationCompleted && !_resourcesDisposed)
            {
                _resourcesDisposed = true;
                disposeResources = true;
            }
        }

        if (disposeResources)
        {
            DisposeResources();
        }
    }

    private void DisposeResources()
    {
        _httpClient.Dispose();
        _concurrencyGate.Dispose();
        _disposeCts.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (IsDisposed)
        {
            throw CreateDisposedException();
        }
    }

    private static AiProviderException CreateDisposedException()
    {
        return new AiProviderException(AiProviderErrorCategory.Disposed, "Ollama provider has been disposed.", innerException: new ObjectDisposedException(nameof(OllamaChatProvider)));
    }

    private AiProviderException CreateTimeoutException(Exception innerException)
    {
        return new AiProviderException(
            AiProviderErrorCategory.Timeout,
            $"Ollama inference deadline exceeded ({_options.InferenceTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s).",
            isTransient: true,
            innerException: innerException);
    }

    private void SafeRelease()
    {
        try
        {
            _concurrencyGate.Release();
        }
        catch (ObjectDisposedException)
        {
            // Disposal can race with release; no further work is possible.
        }
    }

    private void EmitDiagnostic(
        string correlationId,
        string operation,
        string? model,
        double? queueMs,
        double? elapsedMs,
        string outcome,
        AiProviderErrorCategory? errorCategory,
        ChatCompletionStatus? completionStatus = null)
    {
        try
        {
            var diag = new ProviderOperationDiagnostic
            {
                CorrelationId = correlationId,
                Operation = operation,
                Model = model,
                QueueDurationMs = queueMs,
                ElapsedMs = elapsedMs,
                Outcome = outcome,
                ErrorCategory = errorCategory,
                CompletionStatus = completionStatus,
                TimestampUtc = DateTimeOffset.UtcNow
            };

            if (_diagnosticSink is not null)
            {
                _diagnosticSink(diag);
                return;
            }

            Console.Error.WriteLine($"[localai.provider] {JsonSerializer.Serialize(diag, JsonOptions)}");
        }
        catch
        {
            // Diagnostics must never break provider operations.
        }
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed == 1)
            {
                return;
            }

            _disposed = 1;
        }

        try
        {
            _disposeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
            // Cancellation callbacks must not prevent resource cleanup.
        }
        finally
        {
            bool disposeResources = false;
            lock (_lifecycleLock)
            {
                _cancellationCompleted = true;
                if (_activeOperations <= 0 && !_resourcesDisposed)
                {
                    _resourcesDisposed = true;
                    disposeResources = true;
                }
            }

            if (disposeResources)
            {
                DisposeResources();
            }
        }
    }

    private sealed class OllamaChatResponseDto
    {
        [JsonPropertyName("model")]
        public string? Model { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }

        [JsonPropertyName("message")]
        public OllamaMessageDto? Message { get; set; }

        [JsonPropertyName("done")]
        public bool? Done { get; set; }

        [JsonPropertyName("done_reason")]
        public string? DoneReason { get; set; }

        [JsonPropertyName("prompt_eval_count")]
        public int? PromptEvalCount { get; set; }

        [JsonPropertyName("eval_count")]
        public int? EvalCount { get; set; }

        [JsonPropertyName("total_duration")]
        public long? TotalDuration { get; set; }

        [JsonPropertyName("load_duration")]
        public long? LoadDuration { get; set; }

        [JsonPropertyName("prompt_eval_duration")]
        public long? PromptEvalDuration { get; set; }

        [JsonPropertyName("eval_duration")]
        public long? EvalDuration { get; set; }
    }

    private sealed class OllamaMessageDto
    {
        [JsonPropertyName("role")]
        public string? Role { get; set; }

        [JsonPropertyName("content")]
        public string? Content { get; set; }

        [JsonPropertyName("thinking")]
        public string? Thinking { get; set; }

        [JsonPropertyName("reasoning")]
        public string? Reasoning { get; set; }
    }

    private sealed class OllamaTagsResponseDto
    {
        [JsonPropertyName("models")]
        public List<OllamaModelDto?>? Models { get; set; }
    }

    private sealed class OllamaModelDto
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }
}
