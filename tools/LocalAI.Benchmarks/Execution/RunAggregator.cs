using LocalAI.Benchmarks.Model;

namespace LocalAI.Benchmarks.Execution;

public sealed class RunAggregator
{
    public IReadOnlyList<CaseSummary> Summarize(IReadOnlyList<BenchmarkRunResult> runs)
    {
        return runs
            .GroupBy(r => new { r.CaseId, r.Category, r.Model, r.Mode, Residency = NormalizeResidency(r.ObservedResidencyState) })
            .Select(g =>
            {
                var measured = g.Where(r => !r.IsWarmup).ToList();
                var successfulLatency = measured
                    .Where(r => r.TransportSuccess && !r.TimedOut && !r.Cancelled && r.WallClockMs.HasValue)
                    .Select(r => r.WallClockMs!.Value)
                    .OrderBy(x => x)
                    .ToList();
                var failedLatency = measured
                    .Where(r => (!r.TransportSuccess || r.TimedOut || r.InfrastructureFailure) && r.WallClockMs.HasValue)
                    .Select(r => r.WallClockMs!.Value)
                    .OrderBy(x => x)
                    .ToList();
                var tps = measured
                    .Where(r => r.TokensPerSecond.HasValue)
                    .Select(r => r.TokensPerSecond!.Value)
                    .OrderBy(x => x)
                    .ToList();

                var automatedEligible = measured.Where(r => r.AutomatedValidationPassed.HasValue).ToList();
                var taskEligible = measured.Where(r => r.TaskDisposition is TaskDisposition.Passed or TaskDisposition.Failed).ToList();

                return new CaseSummary
                {
                    CaseId = g.Key.CaseId,
                    Category = g.Key.Category,
                    Model = g.Key.Model,
                    Mode = g.Key.Mode,
                    ObservedResidencyState = g.Key.Residency,
                    SampleCount = g.Count(),
                    MeasuredCount = measured.Count,
                    TransportSuccessCount = measured.Count(r => r.TransportSuccess),
                    GenerationCompletedCount = measured.Count(r => r.GenerationCompleted),
                    AutomatedValidationPassCount = measured.Count(r => r.AutomatedValidationPassed == true),
                    AutomatedValidationFailCount = measured.Count(r => r.AutomatedValidationPassed == false),
                    TaskPassedCount = measured.Count(r => r.TaskDisposition == TaskDisposition.Passed),
                    TaskFailedCount = measured.Count(r => r.TaskDisposition == TaskDisposition.Failed),
                    ManualReviewRequiredCount = measured.Count(r => r.TaskDisposition == TaskDisposition.ManualReviewRequired || r.ManualReviewRequired),
                    UnsupportedCount = measured.Count(r => r.TaskDisposition == TaskDisposition.Unsupported),
                    UnevaluatedCount = measured.Count(r => r.TaskDisposition == TaskDisposition.Unevaluated),
                    InfrastructureFailureCount = measured.Count(r => r.TaskDisposition == TaskDisposition.InfrastructureFailure),
                    CancelledCount = measured.Count(r => r.TaskDisposition == TaskDisposition.Cancelled),
                    TimedOutCount = measured.Count(r => r.TaskDisposition == TaskDisposition.TimedOut),
                    EligibleAutomatedDenominator = automatedEligible.Count,
                    EligibleTaskDenominator = taskEligible.Count,
                    SuccessfulWallClockMedianMs = Median(successfulLatency),
                    SuccessfulWallClockMinMs = successfulLatency.Count > 0 ? successfulLatency.Min() : null,
                    SuccessfulWallClockMaxMs = successfulLatency.Count > 0 ? successfulLatency.Max() : null,
                    FailedOrTimeoutWallClockMedianMs = Median(failedLatency),
                    TokensPerSecondMedian = Median(tps),
                    TokensPerSecondMin = tps.Count > 0 ? tps.Min() : null,
                    TokensPerSecondMax = tps.Count > 0 ? tps.Max() : null
                };
            })
            .OrderBy(s => s.Model).ThenBy(s => s.Category).ThenBy(s => s.CaseId).ThenBy(s => s.Mode).ThenBy(s => s.ObservedResidencyState)
            .ToList();
    }

    public IReadOnlyList<CategorySummary> SummarizeCategories(IReadOnlyList<BenchmarkRunResult> runs)
    {
        return runs
            .Where(r => !r.IsWarmup)
            .GroupBy(r => new { r.Category, r.Model, r.Mode })
            .Select(g =>
            {
                var automatedEligible = g.Count(r => r.AutomatedValidationPassed.HasValue);
                var taskEligible = g.Count(r => r.TaskDisposition is TaskDisposition.Passed or TaskDisposition.Failed);
                var automatedPass = g.Count(r => r.AutomatedValidationPassed == true);
                var taskPass = g.Count(r => r.TaskDisposition == TaskDisposition.Passed);
                return new CategorySummary
                {
                    Category = g.Key.Category,
                    Model = g.Key.Model,
                    Mode = g.Key.Mode,
                    TotalCases = g.Select(r => r.CaseId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    MeasuredCount = g.Count(),
                    TransportSuccessCount = g.Count(r => r.TransportSuccess),
                    GenerationCompletedCount = g.Count(r => r.GenerationCompleted),
                    AutomatedValidationPassCount = automatedPass,
                    AutomatedValidationFailCount = g.Count(r => r.AutomatedValidationPassed == false),
                    TaskPassedCount = taskPass,
                    TaskFailedCount = g.Count(r => r.TaskDisposition == TaskDisposition.Failed),
                    ManualReviewRequiredCount = g.Count(r => r.TaskDisposition == TaskDisposition.ManualReviewRequired || r.ManualReviewRequired),
                    UnsupportedCount = g.Count(r => r.TaskDisposition == TaskDisposition.Unsupported),
                    UnevaluatedCount = g.Count(r => r.TaskDisposition == TaskDisposition.Unevaluated),
                    InfrastructureFailureCount = g.Count(r => r.TaskDisposition == TaskDisposition.InfrastructureFailure),
                    EligibleAutomatedDenominator = automatedEligible,
                    EligibleTaskDenominator = taskEligible,
                    AutomatedValidationPassRate = automatedEligible > 0 ? (double)automatedPass / automatedEligible : null,
                    TaskPassRate = taskEligible > 0 ? (double)taskPass / taskEligible : null
                };
            })
            .OrderBy(s => s.Model).ThenBy(s => s.Category).ThenBy(s => s.Mode)
            .ToList();
    }

    public BenchmarkReportTotals Totals(IReadOnlyList<BenchmarkRunResult> runs)
    {
        var measured = runs.Where(r => !r.IsWarmup).ToList();
        return new BenchmarkReportTotals
        {
            TotalRuns = runs.Count,
            MeasuredRuns = measured.Count,
            WarmupRuns = runs.Count(r => r.IsWarmup),
            TransportSuccesses = measured.Count(r => r.TransportSuccess),
            GenerationCompleted = measured.Count(r => r.GenerationCompleted),
            AutomatedValidationPassed = measured.Count(r => r.AutomatedValidationPassed == true),
            AutomatedValidationFailed = measured.Count(r => r.AutomatedValidationPassed == false),
            TaskPassed = measured.Count(r => r.TaskDisposition == TaskDisposition.Passed),
            TaskFailed = measured.Count(r => r.TaskDisposition == TaskDisposition.Failed),
            ManualReviewRequired = measured.Count(r => r.TaskDisposition == TaskDisposition.ManualReviewRequired || r.ManualReviewRequired),
            Unsupported = measured.Count(r => r.TaskDisposition == TaskDisposition.Unsupported),
            Unevaluated = measured.Count(r => r.TaskDisposition == TaskDisposition.Unevaluated),
            InfrastructureFailures = measured.Count(r => r.TaskDisposition == TaskDisposition.InfrastructureFailure),
            Cancelled = measured.Count(r => r.TaskDisposition == TaskDisposition.Cancelled),
            TimedOut = measured.Count(r => r.TaskDisposition == TaskDisposition.TimedOut),
            EligibleAutomatedDenominator = measured.Count(r => r.AutomatedValidationPassed.HasValue),
            EligibleTaskDenominator = measured.Count(r => r.TaskDisposition is TaskDisposition.Passed or TaskDisposition.Failed)
        };
    }

    public static double? Median(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0)
        {
            return null;
        }

        var mid = sorted.Count / 2;
        if (sorted.Count % 2 == 1)
        {
            return sorted[mid];
        }

        return (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private static string NormalizeResidency(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim().ToLowerInvariant();
    }
}
