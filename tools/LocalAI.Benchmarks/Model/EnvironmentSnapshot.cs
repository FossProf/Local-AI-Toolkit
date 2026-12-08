namespace LocalAI.Benchmarks.Model;

public sealed record EnvironmentSnapshot
{
    public required DateTimeOffset CapturedAtUtc { get; init; }
    public string? Os { get; init; }
    public string? Cpu { get; init; }
    public int? LogicalProcessors { get; init; }
    public double? TotalRamGb { get; init; }
    public double? AvailableRamGb { get; init; }
    public string? DotnetRuntime { get; init; }
    public string? ProviderName { get; init; }
    public string? ProviderVersion { get; init; }
    public string? ProviderEndpoint { get; init; }
    public IReadOnlyList<ModelRuntimeInfo> Models { get; init; } = [];
    public string? Notes { get; init; }
}

public sealed record ModelRuntimeInfo
{
    public required string Name { get; init; }
    public bool? Loaded { get; init; }
    public string? ParameterSize { get; init; }
    public string? Quantization { get; init; }
    public long? SizeBytes { get; init; }
    public long? VramBytes { get; init; }
    public string? ProcessorPlacement { get; init; }
    public string? RawDetails { get; init; }
}
