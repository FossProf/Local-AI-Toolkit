namespace LocalAI.Core.Models;

public sealed record TimingMetrics
{
    public TimeSpan? TotalDuration { get; init; }
    public TimeSpan? LoadDuration { get; init; }
    public TimeSpan? PromptEvalDuration { get; init; }
    public TimeSpan? EvalDuration { get; init; }
}
