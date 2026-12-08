namespace LocalAI.Core.Models;

public sealed record ProviderHealthStatus
{
    public required string ProviderId { get; init; }
    public required bool IsReachable { get; init; }
    public required bool IsModelAvailable { get; init; }
    public required bool IsReady { get; init; }
    public string? ProviderVersion { get; init; }
    public string? Endpoint { get; init; }
    public string? Model { get; init; }
    public string? Message { get; init; }
    public double? LatencyMs { get; init; }
    public DateTimeOffset CheckedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public string? ErrorCategory { get; init; }
}
