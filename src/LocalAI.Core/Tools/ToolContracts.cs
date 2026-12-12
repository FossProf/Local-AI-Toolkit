using System.Text.Json;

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

public sealed record ValidatedToolInvocation
{
    public required ToolInvocationRequest Request { get; init; }
    public required ToolDefinition Definition { get; init; }
    public required JsonElement Arguments { get; init; }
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

public sealed record ToolInvocationError
{
    public required ToolErrorCode Code { get; init; }
    public required string Message { get; init; }
    public IReadOnlyList<string> Diagnostics { get; init; } = [];
}

public sealed record ToolInvocationResult
{
    public required Guid InvocationId { get; init; }
    public required string ToolId { get; init; }
    public required ToolInvocationStatus Status { get; init; }
    public string? OutputJson { get; init; }
    public ToolInvocationError? Error { get; init; }
}

public interface IToolHandler
{
    Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default);
}
