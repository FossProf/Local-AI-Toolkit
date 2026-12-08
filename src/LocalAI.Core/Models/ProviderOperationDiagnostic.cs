namespace LocalAI.Core.Models;

public sealed record ProviderOperationDiagnostic
{
    public required string CorrelationId { get; init; }
    public required string Operation { get; init; }
    public string? Model { get; init; }
    public double? QueueDurationMs { get; init; }
    public double? ElapsedMs { get; init; }
    public required string Outcome { get; init; }
    public AiProviderErrorCategory? ErrorCategory { get; init; }
    public ChatCompletionStatus? CompletionStatus { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
}
