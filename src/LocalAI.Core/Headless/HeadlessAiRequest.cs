using LocalAI.Core.Context;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;

namespace LocalAI.Core.Headless;

public sealed record HeadlessAiRequest
{
    public required string Input { get; init; }
    public AiProfile? Profile { get; init; }
    public ProfileResolutionOverrides? Overrides { get; init; }
    public ProfileResolutionDefaults? Defaults { get; init; }
    public IReadOnlyList<HostContextItem>? Context { get; init; }
    public ContextBudget? ContextBudget { get; init; }
}

public enum HeadlessExecutionOutcome
{
    Completed,
    LengthLimited,
    Cancelled,
    TimedOut,
    Failed
}

public sealed record HeadlessAiResult
{
    public required string Content { get; init; }
    public string? ReasoningContent { get; init; }
    public string? Model { get; init; }
    public required HeadlessExecutionOutcome Outcome { get; init; }
    public ChatCompletionStatus? CompletionStatus { get; init; }
    public string? FinishReason { get; init; }
    public UsageMetrics? Usage { get; init; }
    public TimingMetrics? Timing { get; init; }
    public AiProviderErrorCategory? ErrorCategory { get; init; }
    public string? ErrorMessage { get; init; }
    public string? PrimaryErrorMessage { get; init; }
    public string? CleanupErrorMessage { get; init; }
    public bool IsSuccess => Outcome == HeadlessExecutionOutcome.Completed;
}

public abstract record HeadlessAiStreamUpdate
{
    public abstract bool IsTerminal { get; }
}

public sealed record HeadlessAiDelta : HeadlessAiStreamUpdate
{
    public string? Content { get; init; }
    public string? Reasoning { get; init; }
    public override bool IsTerminal => false;
}

public sealed record HeadlessAiCompleted : HeadlessAiStreamUpdate
{
    public required HeadlessAiResult Result { get; init; }
    public override bool IsTerminal => true;
}
