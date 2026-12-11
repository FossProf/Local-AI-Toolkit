using System.Text.Json;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Context;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;

namespace LocalAI.Core.Headless;

public enum StructuredValidationOutcome
{
    NotAttempted,
    Valid,
    InvalidRequest,
    UnsupportedProvider,
    InvalidSchema,
    MalformedJson,
    SchemaViolation,
    ResourceLimit
}

public sealed record StructuredAiRequest
{
    public required string Input { get; init; }
    public required string SchemaJson { get; init; }
    public AiProfile? Profile { get; init; }
    public ProfileResolutionOverrides? Overrides { get; init; }
    public ProfileResolutionDefaults? Defaults { get; init; }
    public IReadOnlyList<HostContextItem>? Context { get; init; }
    public ContextBudget? ContextBudget { get; init; }
    public int MaxSchemaCharacters { get; init; } = StructuredAiLimits.DefaultMaxSchemaCharacters;
    public int MaxResponseCharacters { get; init; } = StructuredAiLimits.DefaultMaxResponseCharacters;
}

public sealed record StructuredAiResult
{
    public required string RawResponse { get; init; }
    public string? ReasoningContent { get; init; }
    public string? Model { get; init; }
    public required HeadlessExecutionOutcome InferenceOutcome { get; init; }
    public ChatCompletionStatus? CompletionStatus { get; init; }
    public StructuredValidationOutcome ValidationOutcome { get; init; }
    public IReadOnlyList<string> Diagnostics { get; init; } = [];
    public JsonElement? ValidatedJson { get; init; }
    public UsageMetrics? Usage { get; init; }
    public TimingMetrics? Timing { get; init; }
    public AiProviderErrorCategory? ErrorCategory { get; init; }
    public string? ErrorMessage { get; init; }
    public bool IsStructuredSuccess => InferenceOutcome == HeadlessExecutionOutcome.Completed && ValidationOutcome == StructuredValidationOutcome.Valid;

    public T Deserialize<T>(JsonSerializerOptions? options = null)
    {
        if (!IsStructuredSuccess || ValidatedJson is not { } value)
        {
            throw new InvalidOperationException("A validated structured result is required before deserialization.");
        }

        options ??= new JsonSerializerOptions(JsonSerializerDefaults.Web);
        return value.Deserialize<T>(options) ?? throw new JsonException("Validated JSON deserialized to null.");
    }
}

public static class StructuredAiLimits
{
    public const int DefaultMaxSchemaCharacters = 64 * 1024;
    public const int DefaultMaxResponseCharacters = 1024 * 1024;
}

internal static class StructuredSchema
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "$schema", "type", "properties", "required", "additionalProperties", "items",
        "enum", "const", "minLength", "maxLength", "minimum", "maximum", "minItems", "maxItems"
    };

    public static JsonDocument ParseAndValidate(string schemaJson, int maxCharacters)
    {
        if (string.IsNullOrWhiteSpace(schemaJson) || schemaJson.Length > maxCharacters)
            throw new StructuredSchemaException(StructuredValidationOutcome.ResourceLimit, "Schema is empty or exceeds the configured character limit.");
        JsonDocument document;
        try { document = JsonDocument.Parse(schemaJson); }
        catch (JsonException ex) { throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, "Schema is not valid JSON.", ex); }
        try
        {
            ValidateSchemaNode(document.RootElement, "$");
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    public static IReadOnlyList<string> Validate(JsonElement value, JsonElement schema) => ValidateNode(value, schema, "$", new List<string>());

    private static void ValidateSchemaNode(JsonElement node, string path)
    {
        if (node.ValueKind != JsonValueKind.Object) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Schema node {path} must be an object.");
        foreach (var property in node.EnumerateObject())
        {
            if (!Keywords.Contains(property.Name) || property.Name == "$ref")
                throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Unsupported schema keyword '{property.Name}' at {path}.");
        }
        if (node.TryGetProperty("$schema", out var dialect) && dialect.ValueKind == JsonValueKind.String && dialect.GetString() is not null && !dialect.GetString()!.Contains("2020-12", StringComparison.Ordinal))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, "Only JSON Schema 2020-12 is supported.");
        if (node.TryGetProperty("type", out var type))
        {
            if (type.ValueKind == JsonValueKind.String)
            {
                ValidateTypeName(type.GetString(), path);
            }
            else if (type.ValueKind == JsonValueKind.Array)
            {
                if (type.GetArrayLength() == 0 || type.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
                    throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"type at {path} must contain one or more type names.");
                foreach (var name in type.EnumerateArray()) ValidateTypeName(name.GetString(), path);
            }
            else
            {
                throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"type at {path} must be a string or array.");
            }
        }
        if (node.TryGetProperty("required", out var required) && (required.ValueKind != JsonValueKind.Array || required.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String)))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"required at {path} must be an array of strings.");
        if (node.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind is not (JsonValueKind.False or JsonValueKind.True))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Only boolean additionalProperties is supported at {path}.");
        if (node.TryGetProperty("properties", out var properties))
        {
            if (properties.ValueKind != JsonValueKind.Object) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"properties at {path} must be an object.");
            foreach (var p in properties.EnumerateObject()) ValidateSchemaNode(p.Value, $"{path}.properties.{p.Name}");
        }
        if (node.TryGetProperty("items", out var items)) ValidateSchemaNode(items, $"{path}.items");
    }

    private static List<string> ValidateNode(JsonElement value, JsonElement schema, string path, List<string> errors)
    {
        if (schema.TryGetProperty("type", out var type))
        {
            var matches = type.ValueKind == JsonValueKind.String ? MatchesType(value, type.GetString()!) : type.EnumerateArray().Any(x => MatchesType(value, x.GetString()!));
            if (!matches) { errors.Add($"{path}: expected {type.GetRawText()}."); return errors; }
        }
        if (schema.TryGetProperty("enum", out var enumeration) && !enumeration.EnumerateArray().Any(x => x.GetRawText() == value.GetRawText())) errors.Add($"{path}: value is not in enum.");
        if (schema.TryGetProperty("const", out var constant) && constant.GetRawText() != value.GetRawText()) errors.Add($"{path}: value does not match const.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var required)) foreach (var name in required.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)) if (!value.TryGetProperty(name, out _)) errors.Add($"{path}: required property '{name}' is missing.");
            var properties = schema.TryGetProperty("properties", out var p) ? p : default;
            var allowAdditional = !schema.TryGetProperty("additionalProperties", out var additional) || additional.ValueKind != JsonValueKind.False;
            foreach (var property in value.EnumerateObject())
            {
                if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(property.Name, out var child)) ValidateNode(property.Value, child, $"{path}.{property.Name}", errors);
                else if (!allowAdditional) errors.Add($"{path}: additional property '{property.Name}' is not allowed.");
            }
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items)) foreach (var item in value.EnumerateArray()) ValidateNode(item, items, path + "[]", errors);
        if (value.ValueKind == JsonValueKind.Array)
        {
            var count = value.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItems) && count < minItems.GetInt32()) errors.Add($"{path}: array is shorter than minItems.");
            if (schema.TryGetProperty("maxItems", out var maxItems) && count > maxItems.GetInt32()) errors.Add($"{path}: array exceeds maxItems.");
        }
        if (value.ValueKind == JsonValueKind.String)
        {
            var length = value.GetString()!.Length;
            if (schema.TryGetProperty("minLength", out var min) && length < min.GetInt32()) errors.Add($"{path}: string is shorter than minLength.");
            if (schema.TryGetProperty("maxLength", out var max) && length > max.GetInt32()) errors.Add($"{path}: string exceeds maxLength.");
        }
        return errors;
    }

    private static bool MatchesType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false
    };

    private static void ValidateTypeName(string? type, string path)
    {
        if (type is not ("object" or "array" or "string" or "number" or "integer" or "boolean" or "null"))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Unsupported type '{type}' at {path}.");
    }
}

internal sealed class StructuredSchemaException(StructuredValidationOutcome outcome, string message, Exception? inner = null) : Exception(message, inner)
{
    public StructuredValidationOutcome Outcome { get; } = outcome;
}
