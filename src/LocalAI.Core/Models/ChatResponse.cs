namespace LocalAI.Core.Models;

public enum ChatCompletionStatus
{
    Completed,
    LengthLimited,
    Failed
}

public sealed record ChatResponse
{
    public required string Content { get; init; }
    public required string Model { get; init; }
    public required ChatCompletionStatus Status { get; init; }
    public string? FinishReason { get; init; }
    public UsageMetrics? Usage { get; init; }
    public TimingMetrics? Timing { get; init; }
    public bool IsSuccess => Status == ChatCompletionStatus.Completed;
}
