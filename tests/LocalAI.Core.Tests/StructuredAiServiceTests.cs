using System.Text.Json;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Headless;
using LocalAI.Core.Models;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class StructuredAiServiceTests
{
    private const string ObjectSchema = "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":\"object\",\"properties\":{\"marker\":{\"type\":\"string\"}},\"required\":[\"marker\"],\"additionalProperties\":false}";

    [Fact]
    public async Task ValidatesAndDeserializesNativeStructuredResponse()
    {
        using var provider = new FakeStructuredProvider { Response = "{\"marker\":\"STRUCTURED_OK\"}" };
        var result = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "marker", SchemaJson = ObjectSchema });

        Assert.True(result.IsStructuredSuccess);
        Assert.Equal(StructuredValidationOutcome.Valid, result.ValidationOutcome);
        Assert.Equal("STRUCTURED_OK", result.Deserialize<MarkerDto>().Marker);
        Assert.NotNull(provider.Request);
        Assert.Equal("object", provider.Request!.Schema.GetProperty("type").GetString());
    }

    [Fact]
    public async Task PreservesRawMalformedAndSchemaInvalidResponses()
    {
        using var provider = new FakeStructuredProvider { Response = "not-json" };
        var malformed = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = ObjectSchema });
        Assert.Equal(StructuredValidationOutcome.MalformedJson, malformed.ValidationOutcome);
        Assert.Equal("not-json", malformed.RawResponse);

        provider.Response = "{\"other\":true}";
        var invalid = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = ObjectSchema });
        Assert.Equal(StructuredValidationOutcome.SchemaViolation, invalid.ValidationOutcome);
        Assert.Contains("required", string.Join(" ", invalid.Diagnostics), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectsInvalidSchemaBeforeInferenceAndUnsupportedProviderExplicitly()
    {
        using var structured = new FakeStructuredProvider();
        var invalid = await new HeadlessAiService(structured).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = "{\"$ref\":\"https://example.invalid/schema\"}" });
        Assert.Equal(StructuredValidationOutcome.InvalidSchema, invalid.ValidationOutcome);
        Assert.Null(structured.Request);

        using var textOnly = new TextOnlyProvider();
        var unsupported = await new HeadlessAiService(textOnly).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = ObjectSchema });
        Assert.Equal(StructuredValidationOutcome.UnsupportedProvider, unsupported.ValidationOutcome);
    }

    [Fact]
    public async Task RejectsLengthLimitedResponseWithoutValidationSuccess()
    {
        using var provider = new FakeStructuredProvider { Status = ChatCompletionStatus.LengthLimited, Response = "{\"marker\":" };
        var result = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = ObjectSchema });
        Assert.Equal(HeadlessExecutionOutcome.LengthLimited, result.InferenceOutcome);
        Assert.Equal(StructuredValidationOutcome.NotAttempted, result.ValidationOutcome);
        Assert.False(result.IsStructuredSuccess);
    }

    private sealed record MarkerDto(string Marker);

    private class TextOnlyProvider : IChatProvider
    {
        public string ProviderId => "text";
        public Task<ChatResponse> SendChatAsync(ChatRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new ChatResponse { Content = "{}", Model = "fake", Status = ChatCompletionStatus.Completed });
        public Task<IReadOnlyList<ModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModelInfo>>([]);
        public Task<bool> IsModelAvailableAsync(string modelName, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealthStatus { ProviderId = ProviderId, IsReachable = true, IsModelAvailable = true, IsReady = true });
        public void Dispose() { }
    }

    private sealed class FakeStructuredProvider : TextOnlyProvider, IStructuredChatProvider
    {
        public string Response { get; set; } = "{\"marker\":\"ok\"}";
        public ChatCompletionStatus Status { get; set; } = ChatCompletionStatus.Completed;
        public StructuredChatRequest? Request { get; private set; }
        public Task<ChatResponse> SendStructuredChatAsync(StructuredChatRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new ChatResponse { Content = Response, Model = "fake", Status = Status });
        }
    }
}
