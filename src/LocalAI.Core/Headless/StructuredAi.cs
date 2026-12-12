using System.Text;
using System.Globalization;
using System.Numerics;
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
    public const int MaxValidationDepth = 64;
    public const int MaxDiagnostics = 128;
    public const int MaxNumericCharacters = 4096;
    public const int MaxNumericSignificantDigits = 29;
    public const int MaxNumericScale = 28;
}

public static class StructuredSchemaValidator
{
    public static void ValidateDefinition(string schemaJson, int maxCharacters = StructuredAiLimits.DefaultMaxSchemaCharacters)
    {
        try
        {
            using var document = StructuredSchema.ParseAndValidate(schemaJson, maxCharacters);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            throw new ArgumentException("The JSON Schema is invalid or outside the supported structured-schema subset.", nameof(schemaJson), ex);
        }
    }

    public static IReadOnlyList<string> ValidateInstance(string schemaJson, string json, int maxSchemaCharacters = StructuredAiLimits.DefaultMaxSchemaCharacters)
    {
        try
        {
            using var schema = StructuredSchema.ParseAndValidate(schemaJson, maxSchemaCharacters);
            using var value = JsonDocument.Parse(json);
            return StructuredSchema.Validate(value.RootElement, schema.RootElement);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("The JSON instance is invalid.", nameof(json), ex);
        }
        catch (Exception ex) when (ex is StructuredSchemaException)
        {
            throw new ArgumentException("The JSON Schema is invalid or outside the supported structured-schema subset.", nameof(schemaJson), ex);
        }
    }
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
            ValidateSchemaNode(document.RootElement, "$", 0);
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    public static IReadOnlyList<string> Validate(JsonElement value, JsonElement schema)
    {
        var errors = new List<string>();
        ValidateResponseDuplicates(value, "$", errors, 0);
        return ValidateNode(value, schema, "$", errors, 0);
    }

    private static void ValidateSchemaNode(JsonElement node, string path, int depth)
    {
        if (depth > StructuredAiLimits.MaxValidationDepth) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, "Schema exceeds the maximum validation depth.");
        if (node.ValueKind != JsonValueKind.Object) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Schema node {path} must be an object.");
        EnsureNoDuplicateProperties(node, path);
        foreach (var property in node.EnumerateObject())
        {
            if (!Keywords.Contains(property.Name) || property.Name == "$ref")
                throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Unsupported schema keyword '{property.Name}' at {path}.");
        }
        if (node.TryGetProperty("$schema", out var dialect) && (dialect.ValueKind != JsonValueKind.String || !string.Equals(dialect.GetString(), "https://json-schema.org/draft/2020-12/schema", StringComparison.Ordinal)))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, "Only the exact JSON Schema 2020-12 dialect is supported.");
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
                var names = type.EnumerateArray().Select(x => x.GetString()!).ToArray();
                if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                    throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"type at {path} must contain unique type names.");
                foreach (var name in type.EnumerateArray()) ValidateTypeName(name.GetString(), path);
            }
            else
            {
                throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"type at {path} must be a string or array.");
            }
        }
        if (node.TryGetProperty("required", out var required))
        {
            if (required.ValueKind != JsonValueKind.Array || required.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
                throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"required at {path} must be an array of strings.");
            var requiredNames = required.EnumerateArray().Select(x => x.GetString()!).ToArray();
            if (requiredNames.Distinct(StringComparer.Ordinal).Count() != requiredNames.Length)
                throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"required at {path} must contain unique names.");
        }
        if (node.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind is not (JsonValueKind.False or JsonValueKind.True))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Only boolean additionalProperties is supported at {path}.");
        if (node.TryGetProperty("properties", out var properties))
        {
            if (properties.ValueKind != JsonValueKind.Object) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"properties at {path} must be an object.");
            EnsureNoDuplicateProperties(properties, $"{path}.properties");
            foreach (var p in properties.EnumerateObject()) ValidateSchemaNode(p.Value, $"{path}.properties.{p.Name}", depth + 1);
        }
        if (node.TryGetProperty("items", out var items)) ValidateSchemaNode(items, $"{path}.items", depth + 1);
        ValidateNonnegativeInteger(node, "minLength", path);
        ValidateNonnegativeInteger(node, "maxLength", path);
        ValidateNonnegativeInteger(node, "minItems", path);
        ValidateNonnegativeInteger(node, "maxItems", path);
        ValidateNumberKeyword(node, "minimum", path);
        ValidateNumberKeyword(node, "maximum", path);
        ValidateOrderedPair(node, "minLength", "maxLength", path);
        ValidateOrderedPair(node, "minItems", "maxItems", path);
        ValidateOrderedNumbers(node, "minimum", "maximum", path);
        if (node.TryGetProperty("enum", out var enumeration)) ValidateEnum(enumeration, path);
        if (node.TryGetProperty("const", out var constant)) ValidateJsonNumbers(constant, $"{path}.const");
    }

    private static void EnsureNoDuplicateProperties(JsonElement element, string path)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Duplicate property '{property.Name}' at {path}.");
        }
    }

    private static void ValidateEnum(JsonElement enumeration, string path)
    {
        if (enumeration.ValueKind != JsonValueKind.Array || enumeration.GetArrayLength() == 0)
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"enum at {path} must be a non-empty array.");
        var values = enumeration.EnumerateArray().ToArray();
        for (var i = 0; i < values.Length; i++)
        {
            ValidateJsonNumbers(values[i], $"{path}.enum[{i}]");
            for (var j = 0; j < i; j++)
            {
                if (SemanticEquals(values[i], values[j], out var unsupported))
                    throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"enum at {path} contains duplicate values.");
                if (unsupported)
                    throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"enum at {path} contains an unsupported numeric representation.");
            }
        }
    }

    private static void ValidateJsonNumbers(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Number && !StructuredNumber.TryParse(element, out _, out var reason))
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"Numeric value at {path} is not exactly representable by the supported numeric contract: {reason}");
        if (element.ValueKind == JsonValueKind.Object)
        {
            EnsureNoDuplicateProperties(element, path);
            foreach (var property in element.EnumerateObject()) ValidateJsonNumbers(property.Value, $"{path}.{property.Name}");
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray()) ValidateJsonNumbers(item, $"{path}[{index++}]");
        }
    }

    private static void ValidateNonnegativeInteger(JsonElement node, string keyword, string path)
    {
        if (!node.TryGetProperty(keyword, out var value)) return;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number) || number < 0 || number > int.MaxValue)
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"{keyword} at {path} must be a nonnegative integer.");
    }

    private static void ValidateNumberKeyword(JsonElement node, string keyword, string path)
    {
        if (!node.TryGetProperty(keyword, out var value)) return;
        string? reason;
        if (value.ValueKind != JsonValueKind.Number)
            reason = "value is not a JSON number";
        else if (StructuredNumber.TryParse(value, out _, out reason))
            return;
        if (reason is not null)
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"{keyword} at {path} must be an exactly representable JSON number: {reason ?? "invalid value"}.");
    }

    private static void ValidateOrderedPair(JsonElement node, string lowerName, string upperName, string path)
    {
        if (!node.TryGetProperty(lowerName, out var lower) || !node.TryGetProperty(upperName, out var upper)) return;
        if (lower.GetInt64() > upper.GetInt64()) throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"{lowerName} cannot exceed {upperName} at {path}.");
    }

    private static void ValidateOrderedNumbers(JsonElement node, string lowerName, string upperName, string path)
    {
        if (!node.TryGetProperty(lowerName, out var lower) || !node.TryGetProperty(upperName, out var upper)) return;
        if (StructuredNumber.TryParse(lower, out var lowerNumber, out _) && StructuredNumber.TryParse(upper, out var upperNumber, out _) && lowerNumber > upperNumber)
            throw new StructuredSchemaException(StructuredValidationOutcome.InvalidSchema, $"{lowerName} cannot exceed {upperName} at {path}.");
    }

    private static List<string> ValidateNode(JsonElement value, JsonElement schema, string path, List<string> errors, int depth)
    {
        if (errors.Count >= StructuredAiLimits.MaxDiagnostics) return errors;
        if (depth > StructuredAiLimits.MaxValidationDepth)
        {
            AddError(errors, "$: response exceeds the maximum validation depth.");
            return errors;
        }
        if (schema.TryGetProperty("type", out var type))
        {
            var matches = type.ValueKind == JsonValueKind.String ? MatchesType(value, type.GetString()!) : type.EnumerateArray().Any(x => MatchesType(value, x.GetString()!));
            if (!matches) { AddError(errors, $"{path}: expected {type.GetRawText()}."); return errors; }
        }
        if (schema.TryGetProperty("enum", out var enumeration))
        {
            var match = false;
            var unsupported = false;
            foreach (var allowed in enumeration.EnumerateArray())
            {
                if (SemanticEquals(value, allowed, out var numericUnsupported)) match = true;
                unsupported |= numericUnsupported;
            }
            if (!match) AddError(errors, unsupported ? $"{path}: value uses an unsupported numeric representation." : $"{path}: value is not in enum.");
        }
        if (schema.TryGetProperty("const", out var constant) && !SemanticEquals(value, constant, out var constUnsupported))
            AddError(errors, constUnsupported ? $"{path}: value uses an unsupported numeric representation." : $"{path}: value does not match const.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var required)) foreach (var name in required.EnumerateArray().Select(x => x.GetString()!)) if (!value.TryGetProperty(name, out _)) AddError(errors, $"{path}: required property '{name}' is missing.");
            var properties = schema.TryGetProperty("properties", out var p) ? p : default;
            var allowAdditional = !schema.TryGetProperty("additionalProperties", out var additional) || additional.GetBoolean();
            foreach (var property in value.EnumerateObject())
            {
                if (properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(property.Name, out var child)) ValidateNode(property.Value, child, $"{path}.{property.Name}", errors, depth + 1);
                else if (!allowAdditional) AddError(errors, $"{path}: additional property '{property.Name}' is not allowed.");
            }
        }
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items)) foreach (var item in value.EnumerateArray()) ValidateNode(item, items, path + "[]", errors, depth + 1);
        if (value.ValueKind == JsonValueKind.Array)
        {
            var count = value.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItems) && count < minItems.GetInt32()) AddError(errors, $"{path}: array is shorter than minItems.");
            if (schema.TryGetProperty("maxItems", out var maxItems) && count > maxItems.GetInt32()) AddError(errors, $"{path}: array exceeds maxItems.");
        }
        if (value.ValueKind == JsonValueKind.String)
        {
            var length = value.GetString()!.EnumerateRunes().Count();
            if (schema.TryGetProperty("minLength", out var min) && length < min.GetInt32()) AddError(errors, $"{path}: string is shorter than minLength.");
            if (schema.TryGetProperty("maxLength", out var max) && length > max.GetInt32()) AddError(errors, $"{path}: string exceeds maxLength.");
        }
        var number = 0m;
        if (value.ValueKind == JsonValueKind.Number && !StructuredNumber.TryParse(value, out number, out var numericReason))
        {
            AddError(errors, $"{path}: numeric representation is not exactly supported ({numericReason}).");
        }
        else if (value.ValueKind == JsonValueKind.Number)
        {
            if (schema.TryGetProperty("minimum", out var minimum) && StructuredNumber.TryParse(minimum, out var minimumNumber, out _) && number < minimumNumber) AddError(errors, $"{path}: number is below minimum.");
            if (schema.TryGetProperty("maximum", out var maximum) && StructuredNumber.TryParse(maximum, out var maximumNumber, out _) && number > maximumNumber) AddError(errors, $"{path}: number exceeds maximum.");
        }
        return errors;
    }

    private static bool MatchesType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number && StructuredNumber.TryParse(value, out _, out _),
        "integer" => value.ValueKind == JsonValueKind.Number && StructuredNumber.TryParse(value, out var number, out _) && decimal.Truncate(number) == number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false
    };

    private static bool SemanticEquals(JsonElement left, JsonElement right, out bool unsupportedNumeric)
    {
        unsupportedNumeric = false;
        if (left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number)
        {
            if (!StructuredNumber.TryParse(left, out var leftNumber, out _) || !StructuredNumber.TryParse(right, out var rightNumber, out _)) { unsupportedNumeric = true; return false; }
            return leftNumber == rightNumber;
        }
        if (left.ValueKind != right.ValueKind) return false;
        return left.ValueKind switch
        {
            JsonValueKind.Object => SemanticObjectEquals(left, right, ref unsupportedNumeric),
            JsonValueKind.Array => SemanticArrayEquals(left, right, ref unsupportedNumeric),
            JsonValueKind.String => string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal),
            JsonValueKind.True or JsonValueKind.False => left.GetBoolean() == right.GetBoolean(),
            JsonValueKind.Null => true,
            _ => left.GetRawText() == right.GetRawText()
        };
    }

    private static bool SemanticObjectEquals(JsonElement left, JsonElement right, ref bool unsupportedNumeric)
    {
        if (left.EnumerateObject().Count() != right.EnumerateObject().Count()) return false;
        foreach (var property in left.EnumerateObject())
        {
            if (!right.TryGetProperty(property.Name, out var other) || !SemanticEquals(property.Value, other, out var childUnsupported)) return false;
            unsupportedNumeric |= childUnsupported;
        }
        return true;
    }

    private static bool SemanticArrayEquals(JsonElement left, JsonElement right, ref bool unsupportedNumeric)
    {
        if (left.GetArrayLength() != right.GetArrayLength()) return false;
        using var leftEnumerator = left.EnumerateArray().GetEnumerator();
        using var rightEnumerator = right.EnumerateArray().GetEnumerator();
        while (leftEnumerator.MoveNext() && rightEnumerator.MoveNext())
        {
            if (!SemanticEquals(leftEnumerator.Current, rightEnumerator.Current, out var childUnsupported)) return false;
            unsupportedNumeric |= childUnsupported;
        }
        return true;
    }

    private static void ValidateResponseDuplicates(JsonElement element, string path, List<string> errors, int depth)
    {
        if (errors.Count >= StructuredAiLimits.MaxDiagnostics) return;
        if (depth > StructuredAiLimits.MaxValidationDepth) { AddError(errors, $"{path}: validation depth limit exceeded."); return; }
        if (element.ValueKind == JsonValueKind.Number && !StructuredNumber.TryParse(element, out _, out var reason))
        {
            AddError(errors, $"{path}: numeric representation is not exactly supported ({reason}).");
            return;
        }
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) AddError(errors, $"{path}: duplicate property '{property.Name}'.");
                ValidateResponseDuplicates(property.Value, $"{path}.{property.Name}", errors, depth + 1);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray()) ValidateResponseDuplicates(item, $"{path}[{index++}]", errors, depth + 1);
        }
    }

    private static void AddError(List<string> errors, string message)
    {
        if (errors.Count < StructuredAiLimits.MaxDiagnostics) errors.Add(message);
    }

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

internal static class StructuredNumber
{
    public static bool TryParse(JsonElement element, out decimal value, out string? reason)
    {
        value = 0m;
        reason = null;
        if (element.ValueKind != JsonValueKind.Number) { reason = "value is not a JSON number"; return false; }
        var raw = element.GetRawText();
        if (raw.Length == 0 || raw.Length > StructuredAiLimits.MaxNumericCharacters) { reason = "numeric lexeme is too large"; return false; }

        var index = 0;
        var negative = false;
        if (raw[index] == '-') { negative = true; index++; }
        var integerStart = index;
        while (index < raw.Length && char.IsDigit(raw[index])) index++;
        var integerDigits = index - integerStart;
        var fractionDigits = 0;
        if (index < raw.Length && raw[index] == '.')
        {
            index++;
            var fractionStart = index;
            while (index < raw.Length && char.IsDigit(raw[index])) index++;
            fractionDigits = index - fractionStart;
        }

        var exponent = 0;
        if (index < raw.Length && (raw[index] == 'e' || raw[index] == 'E'))
        {
            index++;
            var exponentNegative = false;
            if (index < raw.Length && (raw[index] == '+' || raw[index] == '-')) { exponentNegative = raw[index] == '-'; index++; }
            var exponentStart = index;
            var exponentValue = 0;
            while (index < raw.Length && char.IsDigit(raw[index]))
            {
                var digit = raw[index++] - '0';
                if (exponentValue > 409 || (exponentValue == 409 && digit > 6)) { reason = "exponent exceeds the bounded numeric contract"; return false; }
                exponentValue = (exponentValue * 10) + digit;
            }
            if (index == exponentStart) { reason = "exponent has no digits"; return false; }
            exponent = exponentNegative ? -exponentValue : exponentValue;
        }
        if (index != raw.Length || integerDigits == 0) { reason = "numeric lexeme is malformed"; return false; }

        var digits = raw.Substring(integerStart, integerDigits);
        if (fractionDigits > 0) digits += raw.Substring(integerStart + integerDigits + 1, fractionDigits);
        var firstNonZero = 0;
        while (firstNonZero < digits.Length && digits[firstNonZero] == '0') firstNonZero++;
        if (firstNonZero == digits.Length) return true;
        var lastNonZero = digits.Length - 1;
        while (lastNonZero > firstNonZero && digits[lastNonZero] == '0') lastNonZero--;
        var removedTrailingZeros = digits.Length - 1 - lastNonZero;
        var significantDigits = lastNonZero - firstNonZero + 1;
        if (significantDigits > StructuredAiLimits.MaxNumericSignificantDigits) { reason = "numeric precision exceeds the supported exact range"; return false; }

        var scale = fractionDigits - exponent - removedTrailingZeros;
        var significant = digits[firstNonZero..(lastNonZero + 1)].ToString();
        if (scale < 0)
        {
            var appendedZeros = -scale;
            if (significantDigits + appendedZeros > StructuredAiLimits.MaxNumericSignificantDigits) { reason = "numeric magnitude exceeds the supported exact range"; return false; }
            significant += new string('0', appendedZeros);
            scale = 0;
        }
        if (scale > StructuredAiLimits.MaxNumericScale) { reason = "numeric scale would underflow the supported exact range"; return false; }

        if (!BigInteger.TryParse(significant, NumberStyles.None, CultureInfo.InvariantCulture, out var coefficient) || coefficient > new BigInteger(decimal.MaxValue))
        {
            reason = "numeric magnitude exceeds the supported exact range";
            return false;
        }
        var coefficientDecimal = (decimal)coefficient;
        for (var i = 0; i < scale; i++) coefficientDecimal /= 10m;
        value = negative ? -coefficientDecimal : coefficientDecimal;
        return true;
    }
}
