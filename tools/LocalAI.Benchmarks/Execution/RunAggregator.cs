using LocalAI.Benchmarks.Model;

namespace LocalAI.Benchmarks.Execution;

public sealed class RunAggregator
{
    public IReadOnlyList<CaseSummary> Summarize(IReadOnlyList<BenchmarkRunResult> runs)
    {
        return runs
            .GroupBy(r => new { r.CaseId, r.Category, r.Model, r.Mode })
            .Select(g =>
            {
                var measured = g.Where(r => r.WallClockMs.HasValue).Select(r => r.WallClockMs!.Value).OrderBy(x => x).ToList();
                var tps = g.Where(r => r.TokensPerSecond.HasValue).Select(r => r.TokensPerSecond!.Value).OrderBy(x => x).ToList();
                return new CaseSummary
                {
                    CaseId = g.Key.CaseId,
                    Category = g.Key.Category,
                    Model = g.Key.Model,
                    Mode = g.Key.Mode,
                    SampleCount = g.Count(),
                    TransportSuccessCount = g.Count(r => r.TransportSuccess),
                    GenerationCompletedCount = g.Count(r => r.GenerationCompleted),
                    TaskValidationPassCount = g.Count(r => r.TaskValidationPassed == true),
                    TaskValidationFailCount = g.Count(r => r.TaskValidationPassed == false),
                    ManualReviewCount = g.Count(r => r.ManualReviewRequired),
                    UnsupportedCount = g.Count(r => r.Validations.Any(v => v.Status == ValidationStatus.NotApplicable && v.CheckName == "unsupported")),
                    WallClockMedianMs = Median(measured),
                    WallClockMinMs = measured.Count > 0 ? measured.Min() : null,
                    WallClockMaxMs = measured.Count > 0 ? measured.Max() : null,
                    TokensPerSecondMedian = Median(tps),
                    TokensPerSecondMin = tps.Count > 0 ? tps.Min() : null,
                    TokensPerSecondMax = tps.Count > 0 ? tps.Max() : null
                };
            })
            .OrderBy(s => s.Model).ThenBy(s => s.CaseId).ThenBy(s => s.Mode)
            .ToList();
    }

    public BenchmarkReportTotals Totals(IReadOnlyList<BenchmarkRunResult> runs)
    {
        return new BenchmarkReportTotals
        {
            TotalRuns = runs.Count,
            TransportSuccesses = runs.Count(r => r.TransportSuccess),
            GenerationCompleted = runs.Count(r => r.GenerationCompleted),
            TaskValidationPassed = runs.Count(r => r.TaskValidationPassed == true),
            TaskValidationFailed = runs.Count(r => r.TaskValidationPassed == false),
            ManualReviewRequired = runs.Count(r => r.ManualReviewRequired),
            Unsupported = runs.Count(r => r.Validations.Any(v => v.Status == ValidationStatus.NotApplicable && v.CheckName == "unsupported")),
            Cancelled = runs.Count(r => r.Cancelled),
            TimedOut = runs.Count(r => r.TimedOut)
        };
    }

    public static double? Median(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0) return null;
        var mid = sorted.Count / 2;
        if (sorted.Count % 2 == 1) return sorted[mid];
        return (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
