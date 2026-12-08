namespace LocalAI.Benchmarks.Model;

public sealed record BenchmarkRunConfig
{
    public required IReadOnlyList<string> Models { get; init; }
    public required string Endpoint { get; init; }
    public required string Provider { get; init; }
    public required string SuitePath { get; init; }
    public IReadOnlyList<string>? CaseIds { get; init; }
    public int Repetitions { get; init; } = 2;
    public int WarmupRuns { get; init; } = 1;
    public int TimeoutSeconds { get; init; } = 120;
    public double Temperature { get; init; } = 0.1;
    public int ContextWindow { get; init; } = 4096;
    public int? MaxOutputTokens { get; init; }
    public string KeepAlive { get; init; } = "15m";
    public string OutputDirectory { get; init; } = "BenchmarkResults";
    public bool Cold { get; init; }
    public bool Warm { get; init; } = true;
    public bool VerifyCold { get; init; }
}

public enum RunMode { Warm, Cold }

public enum ValidationStatus { Pass, Fail, NotApplicable, ManualReviewRequired }

public enum TaskDisposition
{
    Passed,
    Failed,
    ManualReviewRequired,
    Unsupported,
    Unevaluated,
    InfrastructureFailure,
    Cancelled,
    TimedOut
}

public sealed record CaseValidationResult
{
    public required string CheckName { get; init; }
    public required ValidationStatus Status { get; init; }
    public string? Details { get; init; }
}

public sealed record BenchmarkRunResult
{
    public required string RunId { get; init; }
    public required string CaseId { get; init; }
    public required string Category { get; init; }
    public required string Model { get; init; }
    public required string Provider { get; init; }
    public required DateTimeOffset TimestampUtc { get; init; }
    public required string FixtureVersion { get; init; }
    public required string Suite { get; init; }
    public required int Repetition { get; init; }
    public required RunMode Mode { get; init; }
    public required string RequestedMode { get; init; }
    public required string ObservedResidencyState { get; init; }
    public string? ResidencyEvidence { get; init; }
    public required BenchmarkEffectiveConfig EffectiveConfig { get; init; }
    public bool TransportSuccess { get; init; }
    public bool GenerationCompleted { get; init; }
    public string? CompletionStatus { get; init; }
    public string? FinishReason { get; init; }
    public double? WallClockMs { get; init; }
    public double? ProviderTotalMs { get; init; }
    public double? LoadMs { get; init; }
    public double? PromptEvalMs { get; init; }
    public double? EvalMs { get; init; }
    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }
    public double? TokensPerSecond { get; init; }
    public string? Content { get; init; }
    public string? ReasoningContent { get; init; }
    public IReadOnlyList<CaseValidationResult> Validations { get; init; } = [];
    public bool? AutomatedValidationPassed { get; init; }
    public bool? TaskValidationPassed { get; init; }
    public TaskDisposition TaskDisposition { get; init; }
    public bool ManualReviewRequired { get; init; }
    public bool Unsupported { get; init; }
    public bool InfrastructureFailure { get; init; }
    public bool IsWarmup { get; init; }
    public string? Error { get; init; }
    public bool Cancelled { get; init; }
    public bool TimedOut { get; init; }
}

public sealed record BenchmarkEffectiveConfig
{
    public required string Endpoint { get; init; }
    public required double Temperature { get; init; }
    public required int ContextWindow { get; init; }
    public int? MaxOutputTokens { get; init; }
    public required string KeepAlive { get; init; }
    public required int Concurrency { get; init; }
}
