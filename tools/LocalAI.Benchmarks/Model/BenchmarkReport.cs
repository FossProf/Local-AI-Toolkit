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
    public required BenchmarkReportTotals Totals { get; init; }
}

public sealed record CaseSummary
{
    public required string CaseId { get; init; }
    public required string Category { get; init; }
    public required string Model { get; init; }
    public required RunMode Mode { get; init; }
    public required int SampleCount { get; init; }
    public int TransportSuccessCount { get; init; }
    public int GenerationCompletedCount { get; init; }
    public int TaskValidationPassCount { get; init; }
    public int TaskValidationFailCount { get; init; }
    public int ManualReviewCount { get; init; }
    public int UnsupportedCount { get; init; }
    public double? WallClockMedianMs { get; init; }
    public double? WallClockMinMs { get; init; }
    public double? WallClockMaxMs { get; init; }
    public double? TokensPerSecondMedian { get; init; }
    public double? TokensPerSecondMin { get; init; }
    public double? TokensPerSecondMax { get; init; }
}

public sealed record BenchmarkReportTotals
{
    public int TotalRuns { get; init; }
    public int TransportSuccesses { get; init; }
    public int GenerationCompleted { get; init; }
    public int TaskValidationPassed { get; init; }
    public int TaskValidationFailed { get; init; }
    public int ManualReviewRequired { get; init; }
    public int Unsupported { get; init; }
    public int Cancelled { get; init; }
    public int TimedOut { get; init; }
}
