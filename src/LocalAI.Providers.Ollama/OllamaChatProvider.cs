using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Models;

namespace LocalAI.Providers.Ollama;

public sealed class OllamaChatProvider : IChatProvider, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly OllamaOptions _options;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public OllamaChatProvider(OllamaOptions? options = null, HttpMessageHandler? httpHandler = null)
    {
        _options = options ?? OllamaOptions.Default;
        ValidateEndpoint(_options.Endpoint);

        if (httpHandler is not null)
        {
            if (httpHandler is HttpClientHandler h)
            {
                h.AllowAutoRedirect = false;
            }

            _httpClient = new HttpClient(httpHandler, disposeHandler: false);
            _ownsClient = true;
        }
        else
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            _httpClient = new HttpClient(handler, disposeHandler: true);
            _ownsClient = true;
        }

        _httpClient.BaseAddress = _options.Endpoint;
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public string ProviderId => "ollama";

    public async Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Messages is null || request.Messages.Count == 0)
        {
            throw new ArgumentException("At least one message is required.", nameof(request));
        }

        ValidateEndpoint(_options.Endpoint);
        var model = ResolveModel(request.Model);
        var payload = BuildChatPayload(request, model);

        using var content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Post, "api/chat", content, cancellationToken).ConfigureAwait(false);
        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, body, model);

        OllamaChatResponseDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<OllamaChatResponseDto>(body, JsonOptions)
                  ?? throw new AiProviderException("Ollama returned an empty response.");
        }
        catch (JsonException ex)
        {
            throw new AiProviderException("Ollama returned a malformed response.", ex);
        }

        if (dto.Message is null || dto.Message.Content is null)
        {
            throw new AiProviderException("Ollama returned an incomplete response (missing message content).");
        }

        if (dto.Done is not true)
        {
            throw new AiProviderException("Ollama returned an incomplete response (done flag not set).");
        }

        var status = MapStatus(dto.DoneReason);
        return new ChatResponse
        {
            Content = dto.Message.Content,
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
    }

    public async Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        ValidateEndpoint(_options.Endpoint);
        using var response = await SendAsync(HttpMethod.Get, "api/tags", null, cancellationToken).ConfigureAwait(false);
        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, body, model: null);

        OllamaTagsResponseDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<OllamaTagsResponseDto>(body, JsonOptions)
                  ?? throw new AiProviderException("Ollama returned an empty tags response.");
        }
        catch (JsonException ex)
        {
            throw new AiProviderException("Ollama returned a malformed tags response.", ex);
        }

        var models = dto.Models ?? [];
        return models
            .Where(m => !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new ModelInfo(m.Name!))
            .ToList();
    }

    public async Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            throw new ArgumentException("Model name is required.", nameof(modelName));
        }

        var models = await ListModelsAsync(cancellationToken).ConfigureAwait(false);
        return models.Any(m => string.Equals(m.Name, modelName, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode))
            {
                response.Dispose();
                throw new AiProviderException("Ollama endpoint returned a redirect, which is not allowed.");
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException($"Failed to connect to Ollama at {_options.Endpoint}.", ex);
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
            throw new AiProviderException("Failed to read response from Ollama.", ex);
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string body, string? model)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = TryExtractError(body);
        if (response.StatusCode == HttpStatusCode.NotFound && model is not null)
        {
            throw new AiProviderException($"Ollama model '{model}' was not found. {detail}".Trim());
        }

        var message = $"Ollama request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
        if (!string.IsNullOrWhiteSpace(detail))
        {
            message += " " + detail;
        }

        throw new AiProviderException(message);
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
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            {
                return error.GetString();
            }
        }
        catch (JsonException)
        {
            // ignore non-JSON error body
        }

        return null;
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        return code >= 300 && code < 400;
    }

    private string ResolveModel(string? requestModel)
    {
        var model = string.IsNullOrWhiteSpace(requestModel) ? _options.DefaultModel : requestModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("A model must be specified either in the request or in provider options.");
        }

        return model;
    }

    private Dictionary<string, object?> BuildChatPayload(ChatRequest request, string model)
    {
        var options = request.Options;
        var keepAlive = options?.KeepAlive ?? _options.Defaults.KeepAlive;
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["model"] = model,
            ["messages"] = request.Messages.Select(m => new Dictionary<string, object?>
            {
                ["role"] = MapRole(m.Role),
                ["content"] = m.Content
            }).ToList(),
            ["stream"] = false,
            ["options"] = new Dictionary<string, object?>
            {
                ["temperature"] = options?.Temperature ?? _options.Defaults.Temperature,
                ["num_ctx"] = options?.ContextWindow ?? _options.Defaults.ContextWindow,
                ["num_predict"] = options?.MaxOutputTokens ?? _options.Defaults.MaxOutputTokens
            },
            ["keep_alive"] = FormatKeepAlive(keepAlive)
        };

        return payload;
    }

    private static string FormatKeepAlive(TimeSpan? keepAlive)
    {
        var value = keepAlive ?? TimeSpan.FromMinutes(15);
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
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported chat role.")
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
        ArgumentNullException.ThrowIfNull(endpoint);

        if (!endpoint.IsAbsoluteUri)
        {
            throw new AiProviderException("Ollama endpoint must be an absolute URI.");
        }

        if (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new AiProviderException("Ollama endpoint must use HTTP or HTTPS.");
        }

        if (!IsLoopbackHost(endpoint.Host))
        {
            throw new AiProviderException($"Endpoint '{endpoint}' is not allowed. Remote endpoints require explicit authorization and future security controls; only loopback endpoints are permitted in S1.");
        }
    }

    private static bool IsLoopbackHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            return IPAddress.IsLoopback(ip);
        }

        return false;
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed class OllamaChatResponseDto
    {
        [JsonPropertyName("model")]
        public string? Model { get; set; }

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
    }

    private sealed class OllamaTagsResponseDto
    {
        [JsonPropertyName("models")]
        public List<OllamaModelDto>? Models { get; set; }
    }

    private sealed class OllamaModelDto
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }
}
