namespace LocalAI.Core.Models;

public sealed record UsageMetrics
{
    public int? PromptTokenCount { get; init; }
    public int? CompletionTokenCount { get; init; }
    public int? TotalTokenCount => PromptTokenCount.HasValue && CompletionTokenCount.HasValue
        ? PromptTokenCount.Value + CompletionTokenCount.Value
        : null;
}
