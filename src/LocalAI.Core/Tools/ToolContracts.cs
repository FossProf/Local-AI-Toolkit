using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalAI.Core.Tools;

public enum ToolRiskClassification
{
    ReadOnly,
    Analysis,
    Proposal,
    Modification,
    Destructive,
    SystemExecution
}

public static class ToolContractLimits
{
    public const int MaxToolIdLength = 64;
    public const int MaxDisplayNameLength = 256;
    public const int MaxDescriptionLength = 4096;
    public const int MaxArgumentJsonCharacters = 256 * 1024;
    public const int MaxOutputJsonCharacters = 1024 * 1024;
    public const int MaxScopeIdentityLength = 256;
}

public sealed record ToolDefinition
{
    public required string ToolId { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public required string InputSchemaJson { get; init; }
    public string? OutputSchemaJson { get; init; }
    public required ToolRiskClassification Classification { get; init; }
}

public sealed record ToolInvocationRequest
{
    public required string ToolId { get; init; }
    public required Guid InvocationId { get; init; }
    public required string ArgumentsJson { get; init; }
}

public readonly record struct ToolRegistrationIdentity(Guid RegistryId, Guid RegistrationId, string ToolId);

public sealed record ToolRegistrationSnapshot
{
    public required ToolRegistrationIdentity Identity { get; init; }
    public required ToolDefinition Definition { get; init; }
}

public sealed class ValidatedToolInvocation
{
    private ValidatedToolInvocation(ToolInvocationRequest request, ToolDefinition definition, JsonElement arguments, ToolRegistrationIdentity registration)
    {
        Request = request;
        Definition = definition;
        Arguments = arguments;
        Registration = registration;
        ArgumentsFingerprint = ToolInvocationCorrelation.Compute(request, registration);
    }

    public ToolInvocationRequest Request { get; }
    public ToolDefinition Definition { get; }
    public JsonElement Arguments { get; }
    public ToolRegistrationIdentity Registration { get; }
    public string ArgumentsFingerprint { get; }

    internal static ValidatedToolInvocation Create(ToolInvocationRequest request, ToolDefinition definition, JsonElement arguments, ToolRegistrationIdentity registration) =>
        new(request, definition, arguments, registration);
}

public enum ToolInvocationStatus
{
    Succeeded,
    Failed,
    Cancelled,
    InvalidArguments,
    UnknownTool
}

public enum ToolErrorCode
{
    None,
    InvalidRequest,
    InvalidArguments,
    ToolNotFound,
    Cancelled,
    Failed
}

public sealed class ToolInvocationError
{
    public ToolInvocationError(ToolErrorCode code, string message, IEnumerable<string>? diagnostics = null)
    {
        if (!Enum.IsDefined(code)) throw new ArgumentOutOfRangeException(nameof(code));
        if (code == ToolErrorCode.None) throw new ArgumentException("An invocation error requires a non-None code.", nameof(code));
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("Message is required.", nameof(message));

        Code = code;
        Message = message;
        Diagnostics = Array.AsReadOnly((diagnostics ?? []).ToArray());
    }

    public ToolErrorCode Code { get; }
    public string Message { get; }
    public IReadOnlyList<string> Diagnostics { get; }
}

public sealed class ToolInvocationResult
{
    public ToolInvocationResult(Guid invocationId, string toolId, ToolInvocationStatus status, string? outputJson = null, ToolInvocationError? error = null)
    {
        ToolIdentifier.Validate(toolId, nameof(toolId));
        if (invocationId == Guid.Empty) throw new ArgumentException("InvocationId must not be empty.", nameof(invocationId));
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));
        if (status == ToolInvocationStatus.Succeeded && error is not null) throw new ArgumentException("A succeeded result cannot contain an error.", nameof(error));
        if (status != ToolInvocationStatus.Succeeded && error is null) throw new ArgumentException("A non-success result requires an error.", nameof(error));
        if (error is not null && !Matches(status, error.Code)) throw new ArgumentException("Result status and error code do not match.", nameof(error));
        if (outputJson is not null)
        {
            if (outputJson.Length > ToolContractLimits.MaxOutputJsonCharacters) throw new ArgumentException("OutputJson exceeds the configured character limit.", nameof(outputJson));
            try { using var document = JsonDocument.Parse(outputJson); }
            catch (JsonException ex) { throw new ArgumentException("OutputJson must contain valid JSON.", nameof(outputJson), ex); }
        }

        InvocationId = invocationId;
        ToolId = toolId;
        Status = status;
        OutputJson = outputJson;
        Error = error;
    }

    public Guid InvocationId { get; }
    public string ToolId { get; }
    public ToolInvocationStatus Status { get; }
    public string? OutputJson { get; }
    public ToolInvocationError? Error { get; }

    public void ValidateCorrelation(ToolInvocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InvocationId != InvocationId || !StringComparer.Ordinal.Equals(request.ToolId, ToolId))
            throw new ArgumentException("Result correlation does not match the invocation request.", nameof(request));
    }

    private static bool Matches(ToolInvocationStatus status, ToolErrorCode code) => status switch
    {
        ToolInvocationStatus.Failed => code == ToolErrorCode.Failed,
        ToolInvocationStatus.Cancelled => code == ToolErrorCode.Cancelled,
        ToolInvocationStatus.InvalidArguments => code == ToolErrorCode.InvalidArguments,
        ToolInvocationStatus.UnknownTool => code == ToolErrorCode.ToolNotFound,
        _ => false
    };
}

internal static class ToolIdentifier
{
    private static readonly Regex Pattern = new(@"\A[a-z][a-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static void Validate(string toolId, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(toolId) || toolId.Length > ToolContractLimits.MaxToolIdLength || !Pattern.IsMatch(toolId))
            throw new ArgumentException("ToolId must be 1-64 characters, start with lowercase ASCII a-z, and contain only lowercase ASCII letters, digits, '.', '_' or '-'.", parameterName);
    }
}

internal static class ToolInvocationCorrelation
{
    public static string Compute(ToolInvocationRequest request, ToolRegistrationIdentity registration)
    {
        ArgumentNullException.ThrowIfNull(request);
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, encoding, leaveOpen: true))
        {
            writer.Write(registration.RegistryId.ToByteArray());
            writer.Write(registration.RegistrationId.ToByteArray());
            WriteString(writer, registration.ToolId, encoding);
            writer.Write(request.InvocationId.ToByteArray());
            WriteString(writer, request.ToolId, encoding);
            WriteString(writer, request.ArgumentsJson, encoding);
        }

        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    private static void WriteString(BinaryWriter writer, string value, Encoding encoding)
    {
        byte[] bytes;
        try
        {
            bytes = encoding.GetBytes(value);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("Invocation data contains invalid text encoding.", nameof(value), ex);
        }
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}

public interface IToolHandler
{
    Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default);
}
