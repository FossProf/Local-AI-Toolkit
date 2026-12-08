namespace LocalAI.Benchmarks.Model;

public sealed record BenchmarkReport
{
    public required string SchemaVersion { get; init; }
    public required string RunId { get; init; }
    public required DateTimeOffset StartedAtUtc { get; init; }
    public required DateTimeOffset CompletedAtUtc { get; init; }
    public required BenchmarkRunConfig Config { get; init; }
    public required EnvironmentSnapshot Environment { get; init; }
    public required IReadOnlyList<BenchmarkRunResult> Runs { get; init; }
    public required IReadOnlyList<CaseSummary> Summaries { get; init; }
    public required IReadOnlyList<CategorySummary> CategorySummaries { get; init; }
    public required BenchmarkReportTotals Totals { get; init; }
    public string? ExecutionError { get; init; }
}

public sealed record CaseSummary
{
    public required string CaseId { get; init; }
    public required string Category { get; init; }
    public required string Model { get; init; }
    public required RunMode Mode { get; init; }
    public required string ObservedResidencyState { get; init; }
    public required int SampleCount { get; init; }
    public required int MeasuredCount { get; init; }
    public required int TransportSuccessCount { get; init; }
    public required int GenerationCompletedCount { get; init; }
    public required int AutomatedValidationPassCount { get; init; }
    public required int AutomatedValidationFailCount { get; init; }
    public required int TaskPassedCount { get; init; }
    public required int TaskFailedCount { get; init; }
    public required int ManualReviewRequiredCount { get; init; }
    public required int UnsupportedCount { get; init; }
    public required int UnevaluatedCount { get; init; }
    public required int InfrastructureFailureCount { get; init; }
    public required int CancelledCount { get; init; }
    public required int TimedOutCount { get; init; }
    public required int EligibleAutomatedDenominator { get; init; }
    public required int EligibleTaskDenominator { get; init; }
    public double? SuccessfulWallClockMedianMs { get; init; }
    public double? SuccessfulWallClockMinMs { get; init; }
    public double? SuccessfulWallClockMaxMs { get; init; }
    public double? FailedOrTimeoutWallClockMedianMs { get; init; }
    public double? TokensPerSecondMedian { get; init; }
    public double? TokensPerSecondMin { get; init; }
    public double? TokensPerSecondMax { get; init; }
}

public sealed record CategorySummary
{
    public required string Category { get; init; }
    public required string Model { get; init; }
    public required RunMode Mode { get; init; }
    public int TotalCases { get; init; }
    public int MeasuredCount { get; init; }
    public int TransportSuccessCount { get; init; }
    public int GenerationCompletedCount { get; init; }
    public int AutomatedValidationPassCount { get; init; }
    public int AutomatedValidationFailCount { get; init; }
    public int TaskPassedCount { get; init; }
    public int TaskFailedCount { get; init; }
    public int ManualReviewRequiredCount { get; init; }
    public int UnsupportedCount { get; init; }
    public int UnevaluatedCount { get; init; }
    public int InfrastructureFailureCount { get; init; }
    public int EligibleAutomatedDenominator { get; init; }
    public int EligibleTaskDenominator { get; init; }
    public double? AutomatedValidationPassRate { get; init; }
    public double? TaskPassRate { get; init; }
}

public sealed record BenchmarkReportTotals
{
    public int TotalRuns { get; init; }
    public int MeasuredRuns { get; init; }
    public int WarmupRuns { get; init; }
    public int TransportSuccesses { get; init; }
    public int GenerationCompleted { get; init; }
    public int AutomatedValidationPassed { get; init; }
    public int AutomatedValidationFailed { get; init; }
    public int TaskPassed { get; init; }
    public int TaskFailed { get; init; }
    public int ManualReviewRequired { get; init; }
    public int Unsupported { get; init; }
    public int Unevaluated { get; init; }
    public int InfrastructureFailures { get; init; }
    public int Cancelled { get; init; }
    public int TimedOut { get; init; }
    public int EligibleAutomatedDenominator { get; init; }
    public int EligibleTaskDenominator { get; init; }
}
