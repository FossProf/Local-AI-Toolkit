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

    [Fact]
    public async Task EnforcesNumericBoundsUnicodeLengthsAndSemanticEnumConstEquality()
    {
        using var provider = new FakeStructuredProvider
        {
            Response = "{\"number\":1.0,\"text\":\"😀\",\"object\":{\"b\":2,\"a\":1}}"
        };
        const string schema = "{\"type\":\"object\",\"properties\":{\"number\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":1,\"enum\":[1]},\"text\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":1},\"object\":{\"const\":{\"a\":1,\"b\":2}}},\"required\":[\"number\",\"text\",\"object\"],\"additionalProperties\":false}";
        var valid = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = schema });
        Assert.Equal(StructuredValidationOutcome.Valid, valid.ValidationOutcome);

        provider.Response = "{\"number\":2,\"text\":\"😀\",\"object\":{\"a\":1,\"b\":2}}";
        var invalid = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = schema });
        Assert.Equal(StructuredValidationOutcome.SchemaViolation, invalid.ValidationOutcome);
        Assert.Contains("maximum", string.Join(" ", invalid.Diagnostics), StringComparison.OrdinalIgnoreCase);

        provider.Response = "0";
        const string boundsSchema = "{\"type\":\"number\",\"minimum\":1,\"maximum\":2}";
        var belowMinimum = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = boundsSchema });
        Assert.Equal(StructuredValidationOutcome.SchemaViolation, belowMinimum.ValidationOutcome);
        Assert.Contains("minimum", string.Join(" ", belowMinimum.Diagnostics), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectsMalformedKeywordValuesDuplicatePropertiesAndDoesNotCallProvider()
    {
        using var provider = new FakeStructuredProvider();
        var invalidSchemas = new[]
        {
            "{\"type\":\"string\",\"minLength\":-1}",
            "{\"type\":\"string\",\"minLength\":2,\"maxLength\":1}",
            "{\"type\":[\"string\",\"string\"]}",
            "{\"type\":\"object\",\"required\":[\"a\",\"a\"]}",
            "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"},\"a\":{\"type\":\"number\"}}}",
            "{\"type\":\"string\",\"minimum\":\"one\"}"
        };
        foreach (var schema in invalidSchemas)
        {
            var result = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = schema });
            Assert.True(result.ValidationOutcome == StructuredValidationOutcome.InvalidSchema,
                $"Schema {schema} returned {result.ValidationOutcome}.");
        }
        Assert.Null(provider.Request);
    }

    [Fact]
    public async Task CompletedOversizedResponseRemainsCompletedButFailsValidationResourceLimit()
    {
        using var provider = new FakeStructuredProvider { Response = "{\"marker\":\"12345\"}" };
        var result = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = ObjectSchema, MaxResponseCharacters = 5 });
        Assert.Equal(HeadlessExecutionOutcome.Completed, result.InferenceOutcome);
        Assert.Equal(StructuredValidationOutcome.ResourceLimit, result.ValidationOutcome);
        Assert.Equal("{\"marker\":\"12345\"}", result.RawResponse);
    }

    [Fact]
    public async Task InvalidConfiguredLimitsAreInvalidRequestsBeforeProviderCall()
    {
        using var provider = new FakeStructuredProvider();
        var result = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = ObjectSchema, MaxSchemaCharacters = 0 });
        Assert.Equal(StructuredValidationOutcome.InvalidRequest, result.ValidationOutcome);
        Assert.Null(provider.Request);
    }

    [Fact]
    public async Task ExactNumericContractAcceptsEquivalentExponentsAndRejectsPrecisionUnderflowAndOverflow()
    {
        using var provider = new FakeStructuredProvider { Response = "1000.0" };
        const string schema = "{\"type\":\"number\",\"minimum\":1e3,\"maximum\":1e3,\"enum\":[1e3],\"const\":1e3}";
        var equivalent = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = schema });
        Assert.Equal(StructuredValidationOutcome.Valid, equivalent.ValidationOutcome);
        Assert.Equal(1, provider.StructuredCallCount);

        foreach (var invalidSchema in new[]
        {
            "{\"type\":\"number\",\"minimum\":0.123456789012345678901234567890}",
            "{\"type\":\"number\",\"minimum\":1e-29}",
            "{\"type\":\"number\",\"minimum\":1e1000}"
        })
        {
            var invalid = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = invalidSchema });
            Assert.Equal(StructuredValidationOutcome.InvalidSchema, invalid.ValidationOutcome);
            Assert.Equal(1, provider.StructuredCallCount);
        }
    }

    [Fact]
    public async Task NumericRestrictionsApplyToNestedUnconstrainedValuesAndRejectDuplicateResponseProperties()
    {
        using var provider = new FakeStructuredProvider { Response = "{\"known\":1,\"extra\":[1e-29,2]}" };
        const string schema = "{\"type\":\"object\",\"properties\":{\"known\":{\"type\":\"integer\"}},\"additionalProperties\":true}";
        var nested = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = schema });
        Assert.Equal(StructuredValidationOutcome.SchemaViolation, nested.ValidationOutcome);
        Assert.Contains("numeric", string.Join(" ", nested.Diagnostics), StringComparison.OrdinalIgnoreCase);

        provider.Response = "{\"known\":1,\"known\":2}";
        var duplicate = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = schema });
        Assert.Equal(StructuredValidationOutcome.SchemaViolation, duplicate.ValidationOutcome);
        Assert.Contains("duplicate", string.Join(" ", duplicate.Diagnostics), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ValidatedJsonCanStillFailTypedDeserialization()
    {
        using var provider = new FakeStructuredProvider { Response = "1.5" };
        var result = await new HeadlessAiService(provider).ExecuteStructuredAsync(new StructuredAiRequest { Input = "x", SchemaJson = "{\"type\":\"number\"}" });
        Assert.Equal(StructuredValidationOutcome.Valid, result.ValidationOutcome);
        Assert.Throws<JsonException>(() => result.Deserialize<int>());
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
        public int StructuredCallCount { get; private set; }
        public Task<ChatResponse> SendStructuredChatAsync(StructuredChatRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            StructuredCallCount++;
            return Task.FromResult(new ChatResponse { Content = Response, Model = "fake", Status = Status });
        }
    }
}
