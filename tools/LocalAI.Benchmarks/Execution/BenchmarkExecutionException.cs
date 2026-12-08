namespace LocalAI.Benchmarks.Execution;

public sealed class BenchmarkExecutionException : Exception
{
    public BenchmarkExecutionException(IReadOnlyList<LocalAI.Benchmarks.Model.BenchmarkRunResult> partialRuns, bool cancelled, Exception? ex)
        : base(ex?.Message ?? (cancelled ? "Benchmark cancelled." : "Benchmark execution failed."), ex)
    {
        PartialRuns = partialRuns;
        Cancelled = cancelled;
    }

    public IReadOnlyList<LocalAI.Benchmarks.Model.BenchmarkRunResult> PartialRuns { get; }
    public bool Cancelled { get; }
}
