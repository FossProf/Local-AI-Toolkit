namespace LocalAI.Core.Models;

public abstract record ChatStreamEvent
{
    public abstract bool IsTerminal { get; }
}

public sealed record ChatStreamDelta : ChatStreamEvent
{
    public string? Content { get; init; }
    public string? Reasoning { get; init; }
    public override bool IsTerminal => false;
}

public sealed record ChatStreamCompleted : ChatStreamEvent
{
    public required string Model { get; init; }
    public required ChatCompletionStatus Status { get; init; }
    public string? FinishReason { get; init; }
    public UsageMetrics? Usage { get; init; }
    public TimingMetrics? Timing { get; init; }
    public override bool IsTerminal => true;
    public bool IsSuccess => Status == ChatCompletionStatus.Completed;
}
