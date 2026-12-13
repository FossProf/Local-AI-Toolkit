using LocalAI.Core.Tools;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ToolAuditRecordTests
{
    private static readonly ToolAuditOutcome Success = new(true, ToolHandlerCompletionStatus.Returned,
        ToolInvocationStatus.Succeeded, true, true, ToolExecutionStatus.Succeeded, null, null,
        TimeSpan.FromTicks(1), true);

    [Fact]
    public void EventKindAndAdmissionMustAgreeWithTheOutcome()
    {
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Admitted, outcome: Success));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Interrupted, outcome: Success));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Interrupted, ToolExecutionAdmissionReason.Busy));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed, ToolExecutionAdmissionReason.Busy, Success));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed,
            outcome: NotInvoked(ToolExecutionStatus.Rejected, null)));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed, ToolExecutionAdmissionReason.CallerCancelled,
            NotInvoked(ToolExecutionStatus.Rejected, null)));
        Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed, ToolExecutionAdmissionReason.CallerCancelled,
            NotInvoked(ToolExecutionStatus.Cancelled, ToolExecutionErrorKind.Cancellation) with
            { CleanupErrorKind = ToolExecutionErrorKind.HandlerFailure }));
    }

    [Fact]
    public void HandlerCompletionValidationAndUncertaintyCannotContradictInvocation()
    {
        var contradictory = new[]
        {
            Success with { HandlerInvoked = false },
            Success with { HandlerCompletion = ToolHandlerCompletionStatus.NotInvoked },
            Success with { HandlerCompletion = ToolHandlerCompletionStatus.Faulted, OutputValidationApplicable = false },
            Success with { HandlerReportedStatus = (ToolInvocationStatus)999 },
            Success with { HandlerCompletion = ToolHandlerCompletionStatus.CancellationException, HandlerReportedStatus = null },
            Success with { SideEffectsMayHaveOccurred = false },
            NotInvoked(ToolExecutionStatus.Cancelled, ToolExecutionErrorKind.Cancellation) with { SideEffectsMayHaveOccurred = true },
            Success with { OutputValidationApplicable = false, OutputValidationSucceeded = false },
            Success with { Elapsed = TimeSpan.FromTicks(-1) }
        };
        Assert.All(contradictory, outcome =>
            Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed, outcome: outcome)));
    }

    [Fact]
    public void TerminalStatusRequiresMatchingReportedStatusValidationAndTypedErrors()
    {
        var contradictory = new[]
        {
            Success with { HandlerReportedStatus = null },
            Success with { ErrorKind = ToolExecutionErrorKind.None },
            Success with { CleanupErrorKind = ToolExecutionErrorKind.Timeout },
            Success with { FinalStatus = ToolExecutionStatus.Failed, ErrorKind = ToolExecutionErrorKind.HandlerFailure },
            Success with { FinalStatus = ToolExecutionStatus.TimedOut, ErrorKind = ToolExecutionErrorKind.Cancellation },
            Success with { FinalStatus = ToolExecutionStatus.Cancelled, ErrorKind = null },
            Success with { FinalStatus = ToolExecutionStatus.InvalidHandlerResult, ErrorKind = ToolExecutionErrorKind.InvalidHandlerResult },
            Success with { FinalStatus = ToolExecutionStatus.OutputSchemaViolation, ErrorKind = ToolExecutionErrorKind.InvalidHandlerResult },
            Success with { OutputValidationSucceeded = false }
        };
        Assert.All(contradictory, outcome =>
            Assert.Throws<ArgumentException>(() => Create(ToolAuditEventKind.Completed, outcome: outcome)));
    }

    [Fact]
    public void LegitimateExceptionalOutcomesRetainOnlyObservedEvidence()
    {
        var admitted = Create(ToolAuditEventKind.Admitted);
        var interrupted = Create(ToolAuditEventKind.Interrupted);
        Assert.Null(admitted.Outcome);
        Assert.True(admitted.SideEffectsMayHaveOccurred);
        Assert.Null(interrupted.Outcome);
        Assert.True(interrupted.SideEffectsMayHaveOccurred);

        var outcomes = new[]
        {
            NotInvoked(ToolExecutionStatus.Failed, ToolExecutionErrorKind.HandlerFailure),
            NotInvoked(ToolExecutionStatus.Cancelled, ToolExecutionErrorKind.Cancellation),
            NotInvoked(ToolExecutionStatus.TimedOut, ToolExecutionErrorKind.Timeout),
            Success with { CleanupErrorKind = ToolExecutionErrorKind.HandlerFailure },
            Success with { FinalStatus = ToolExecutionStatus.Cancelled, ErrorKind = ToolExecutionErrorKind.Cancellation },
            Success with
            {
                FinalStatus = ToolExecutionStatus.InvalidHandlerResult, ErrorKind = ToolExecutionErrorKind.InvalidHandlerResult,
                HandlerReportedStatus = null, OutputValidationSucceeded = false
            },
            Success with
            {
                FinalStatus = ToolExecutionStatus.InvalidHandlerResult, ErrorKind = ToolExecutionErrorKind.InvalidHandlerResult,
                OutputValidationApplicable = false
            },
            Success with
            {
                FinalStatus = ToolExecutionStatus.OutputSchemaViolation, ErrorKind = ToolExecutionErrorKind.InvalidHandlerResult,
                OutputValidationSucceeded = false
            }
        };
        Assert.All(outcomes, outcome => Assert.Same(outcome, Create(ToolAuditEventKind.Completed, outcome: outcome).Outcome));
        var cancelledBeforeAdmission = Create(ToolAuditEventKind.Completed, ToolExecutionAdmissionReason.CallerCancelled,
            NotInvoked(ToolExecutionStatus.Cancelled, ToolExecutionErrorKind.Cancellation));
        Assert.False(cancelledBeforeAdmission.SideEffectsMayHaveOccurred);
    }

    [Fact]
    public void AuditPolicyRequiresAnExplicitStoreOrUnauditedSelectionAndBoundsTheDeadline()
    {
        Assert.False(ToolExecutionAuditPolicy.Unaudited.IsEnabled);
        Assert.Null(ToolExecutionAuditPolicy.Unaudited.WriteDeadline);
        Assert.Throws<ArgumentNullException>(() => new ToolExecutionAuditPolicy(null!));
        var store = new UnusedStore();
        Assert.Equal(ToolExecutionAuditPolicy.DefaultWriteDeadline, new ToolExecutionAuditPolicy(store).WriteDeadline);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolExecutionAuditPolicy(store, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ToolExecutionAuditPolicy(store, ToolExecutionAuditPolicy.MaximumWriteDeadline.Add(TimeSpan.FromTicks(1))));
    }

    private static ToolAuditOutcome NotInvoked(ToolExecutionStatus status, ToolExecutionErrorKind? error) =>
        new(false, ToolHandlerCompletionStatus.NotInvoked, null, false, true, status, error, null, TimeSpan.Zero, false);

    private static ToolAuditRecord Create(ToolAuditEventKind kind,
        ToolExecutionAdmissionReason admission = ToolExecutionAdmissionReason.None, ToolAuditOutcome? outcome = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new ToolRegistrationIdentity(Guid.NewGuid(), Guid.NewGuid(), "synthetic.audit"), null,
            DateTimeOffset.UnixEpoch, kind, admission, outcome);

    private sealed class UnusedStore : IToolExecutionAuditStore
    {
        public Task<ToolAuditAppendOutcome> AppendAsync(ToolAuditRecord record, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ToolAuditPage> QueryAsync(ToolAuditQuery query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
