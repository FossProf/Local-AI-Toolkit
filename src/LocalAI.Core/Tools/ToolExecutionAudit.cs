namespace LocalAI.Core.Tools;

public enum ToolAuditEventKind
{
    Admitted = 0,
    Completed = 1,
    Interrupted = 2
}

public sealed record ToolAuditOutcome(
    bool HandlerInvoked,
    ToolHandlerCompletionStatus HandlerCompletion,
    ToolInvocationStatus? HandlerReportedStatus,
    bool OutputValidationApplicable,
    bool OutputValidationSucceeded,
    ToolExecutionStatus FinalStatus,
    ToolExecutionErrorKind? ErrorKind,
    ToolExecutionErrorKind? CleanupErrorKind,
    TimeSpan Elapsed,
    bool SideEffectsMayHaveOccurred);

/// <summary>An append-only, allowlisted event for one execution attempt.</summary>
public sealed record ToolAuditRecord
{
    public ToolAuditRecord(
        Guid recordId, Guid attemptId, Guid executionId, Guid invocationId,
        ToolRegistrationIdentity registration, Guid? approvalRequestId, DateTimeOffset eventAt,
        ToolAuditEventKind kind, ToolExecutionAdmissionReason admissionReason, ToolAuditOutcome? outcome = null)
    {
        if (recordId == Guid.Empty || attemptId == Guid.Empty || executionId == Guid.Empty || invocationId == Guid.Empty ||
            registration.RegistryId == Guid.Empty || registration.RegistrationId == Guid.Empty)
        {
            throw new ArgumentException("Audit identities must be nonempty.");
        }
        ToolIdentifier.Validate(registration.ToolId, nameof(registration));
        if (!Enum.IsDefined(kind) || !Enum.IsDefined(admissionReason) ||
            (kind == ToolAuditEventKind.Completed) != (outcome is not null) ||
            (kind != ToolAuditEventKind.Completed && admissionReason != ToolExecutionAdmissionReason.None))
        {
            throw new ArgumentException("Audit event kind, admission reason, and outcome do not agree.");
        }
        if (outcome is not null)
        {
            ValidateOutcome(outcome, admissionReason);
        }

        RecordId = recordId;
        AttemptId = attemptId;
        ExecutionId = executionId;
        InvocationId = invocationId;
        Registration = registration;
        ApprovalRequestId = approvalRequestId;
        EventAtUtc = eventAt.ToUniversalTime();
        Kind = kind;
        AdmissionReason = admissionReason;
        Outcome = outcome;
    }

    public Guid RecordId { get; }
    public Guid AttemptId { get; }
    public Guid ExecutionId { get; }
    public Guid InvocationId { get; }
    public ToolRegistrationIdentity Registration { get; }
    public Guid? ApprovalRequestId { get; }
    public DateTimeOffset EventAtUtc { get; }
    public ToolAuditEventKind Kind { get; }
    public ToolExecutionAdmissionReason AdmissionReason { get; }
    public ToolAuditOutcome? Outcome { get; }
    public bool SideEffectsMayHaveOccurred => Outcome?.SideEffectsMayHaveOccurred ?? true;

    private static void ValidateOutcome(ToolAuditOutcome outcome, ToolExecutionAdmissionReason admission)
    {
        var returned = outcome.HandlerCompletion == ToolHandlerCompletionStatus.Returned;
        var invoked = outcome.HandlerCompletion != ToolHandlerCompletionStatus.NotInvoked;
        if (!Enum.IsDefined(outcome.HandlerCompletion) || outcome.HandlerInvoked != invoked ||
            outcome.SideEffectsMayHaveOccurred != invoked || outcome.Elapsed < TimeSpan.Zero ||
            (outcome.HandlerReportedStatus is { } reported && (!returned || !Enum.IsDefined(reported))) ||
            (outcome.OutputValidationApplicable ? !returned : !outcome.OutputValidationSucceeded) ||
            outcome.CleanupErrorKind is not (null or ToolExecutionErrorKind.HandlerFailure or ToolExecutionErrorKind.CancellationCallbackFailure) ||
            (!invoked && outcome.CleanupErrorKind == ToolExecutionErrorKind.CancellationCallbackFailure))
        {
            throw new ArgumentException("Handler, validation, cleanup, or side-effect evidence is inconsistent.", nameof(outcome));
        }

        if (admission != ToolExecutionAdmissionReason.None)
        {
            var expectedStatus = admission == ToolExecutionAdmissionReason.CallerCancelled
                ? ToolExecutionStatus.Cancelled : ToolExecutionStatus.Rejected;
            if (invoked || outcome.FinalStatus != expectedStatus || outcome.CleanupErrorKind is not null)
            {
                throw new ArgumentException("Admission and terminal evidence are inconsistent.", nameof(outcome));
            }
        }
        else if (outcome.FinalStatus == ToolExecutionStatus.Rejected)
        {
            throw new ArgumentException("A rejected attempt requires an admission reason.", nameof(outcome));
        }

        var statusMatches = outcome.FinalStatus switch
        {
            ToolExecutionStatus.Rejected => outcome.ErrorKind is null,
            ToolExecutionStatus.Succeeded => outcome.ErrorKind is null &&
                outcome.HandlerReportedStatus == ToolInvocationStatus.Succeeded && outcome.OutputValidationSucceeded,
            ToolExecutionStatus.Failed => outcome.ErrorKind == ToolExecutionErrorKind.HandlerFailure &&
                (!returned || outcome.HandlerReportedStatus == ToolInvocationStatus.Failed),
            ToolExecutionStatus.Cancelled => outcome.ErrorKind == ToolExecutionErrorKind.Cancellation,
            ToolExecutionStatus.TimedOut => outcome.ErrorKind == ToolExecutionErrorKind.Timeout,
            ToolExecutionStatus.InvalidHandlerResult => outcome.ErrorKind == ToolExecutionErrorKind.InvalidHandlerResult && returned &&
                (outcome.HandlerReportedStatus is null or ToolInvocationStatus.InvalidArguments or ToolInvocationStatus.UnknownTool ||
                 (outcome.HandlerReportedStatus == ToolInvocationStatus.Succeeded && !outcome.OutputValidationApplicable)),
            ToolExecutionStatus.OutputSchemaViolation => outcome.ErrorKind == ToolExecutionErrorKind.InvalidHandlerResult &&
                outcome.HandlerReportedStatus == ToolInvocationStatus.Succeeded &&
                outcome.OutputValidationApplicable && !outcome.OutputValidationSucceeded,
            _ => false
        };
        if (!statusMatches)
        {
            throw new ArgumentException("Final execution status and evidence are inconsistent.", nameof(outcome));
        }
    }
}

/// <summary>Pages use an exclusive append-order cursor. The date range is [FromUtc, UntilUtc).</summary>
public sealed class ToolAuditQuery
{
    public const int MaximumPageSize = 200;

    public ToolAuditQuery(
        int pageSize = 50, long afterSequence = 0, Guid? executionId = null, string? toolId = null,
        ToolExecutionStatus? finalStatus = null, DateTimeOffset? fromUtc = null, DateTimeOffset? untilUtc = null,
        ToolAuditEventKind? kind = null, ToolRegistrationIdentity? registration = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaximumPageSize);
        ArgumentOutOfRangeException.ThrowIfNegative(afterSequence);
        if (toolId is not null)
        {
            ToolIdentifier.Validate(toolId, nameof(toolId));
        }
        if (registration is ToolRegistrationIdentity identity)
        {
            ToolIdentifier.Validate(identity.ToolId, nameof(registration));
            if (identity.RegistryId == Guid.Empty || identity.RegistrationId == Guid.Empty ||
                (toolId is not null && !StringComparer.Ordinal.Equals(toolId, identity.ToolId)))
            {
                throw new ArgumentException("Invalid audit registration filter.", nameof(registration));
            }
        }
        if (executionId == Guid.Empty || fromUtc >= untilUtc ||
            (finalStatus.HasValue && !Enum.IsDefined(finalStatus.Value)) ||
            (kind.HasValue && !Enum.IsDefined(kind.Value)))
        {
            throw new ArgumentException("Invalid audit filter.");
        }
        PageSize = pageSize;
        AfterSequence = afterSequence;
        ExecutionId = executionId;
        ToolId = toolId;
        FinalStatus = finalStatus;
        FromUtc = fromUtc?.ToUniversalTime();
        UntilUtc = untilUtc?.ToUniversalTime();
        Kind = kind;
        Registration = registration;
    }

    public int PageSize { get; }
    public long AfterSequence { get; }
    public Guid? ExecutionId { get; }
    public string? ToolId { get; }
    public ToolExecutionStatus? FinalStatus { get; }
    public DateTimeOffset? FromUtc { get; }
    public DateTimeOffset? UntilUtc { get; }
    public ToolAuditEventKind? Kind { get; }
    public ToolRegistrationIdentity? Registration { get; }
}

public sealed class ToolAuditPage(IEnumerable<ToolAuditRecord> records, long? nextAfterSequence)
{
    public IReadOnlyList<ToolAuditRecord> Records { get; } = Array.AsReadOnly(records.ToArray());
    public long? NextAfterSequence { get; } = nextAfterSequence;
}

public enum ToolAuditAppendOutcome
{
    Inserted,
    AlreadyRecorded
}

/// <summary>
/// Appends an immutable event durably before reporting success, or recognizes an exact retry.
/// The append task must stay active until the write has settled, including after cancellation.
/// </summary>
public interface IToolExecutionAuditStore
{
    Task<ToolAuditAppendOutcome> AppendAsync(ToolAuditRecord record, CancellationToken cancellationToken = default);
    Task<ToolAuditPage> QueryAsync(ToolAuditQuery query, CancellationToken cancellationToken = default);
}

public sealed class ToolAuditConflictException() : InvalidOperationException("The audit event conflicts with an existing record.");

public enum ToolAuditWriteStatus
{
    NotAttempted,
    Persisted,
    Failed,
    TimedOut
}

/// <summary>Trusted, immutable configuration shared by every coordinator on an execution authority.</summary>
public sealed class ToolExecutionAuditPolicy
{
    public static ToolExecutionAuditPolicy Unaudited { get; } = new();
    public static TimeSpan DefaultWriteDeadline { get; } = TimeSpan.FromSeconds(5);
    public static TimeSpan MaximumWriteDeadline { get; } = TimeSpan.FromMinutes(1);

    private ToolExecutionAuditPolicy() { }

    public ToolExecutionAuditPolicy(IToolExecutionAuditStore store, TimeSpan? writeDeadline = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        var deadline = writeDeadline ?? DefaultWriteDeadline;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(deadline, TimeSpan.Zero, nameof(writeDeadline));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(deadline, MaximumWriteDeadline, nameof(writeDeadline));
        Store = store;
        WriteDeadline = deadline;
        Clock = timeProvider ?? TimeProvider.System;
    }

    internal IToolExecutionAuditStore? Store { get; }
    internal TimeProvider Clock { get; } = TimeProvider.System;
    public bool IsEnabled => Store is not null;
    public TimeSpan? WriteDeadline { get; }
}

public sealed record ToolAuditPersistenceResult(
    ToolAuditWriteStatus AdmissionWrite,
    ToolAuditWriteStatus TerminalWrite,
    ToolAuditRecord? AdmissionRecord,
    ToolAuditRecord? TerminalRecord);

public sealed class ToolAuditedExecutionResult
{
    internal ToolAuditedExecutionResult(ToolExecutionResult execution) => Execution = execution;

    public ToolExecutionResult Execution { get; }
    public ToolAuditWriteStatus AdmissionWrite => Execution.AuditPersistence!.AdmissionWrite;
    public ToolAuditWriteStatus TerminalWrite => Execution.AuditPersistence!.TerminalWrite;
    public ToolAuditRecord? AdmissionRecord => Execution.AuditPersistence!.AdmissionRecord;
    public ToolAuditRecord? TerminalRecord => Execution.AuditPersistence!.TerminalRecord;
}

internal sealed class ToolExecutionAuditAttempt(ToolExecutionAuditPolicy policy)
{
    private readonly Guid _attemptId = Guid.NewGuid();

    public ToolAuditWriteStatus AdmissionWrite { get; private set; }
    public ToolAuditWriteStatus TerminalWrite { get; private set; }
    public ToolAuditRecord? AdmissionRecord { get; private set; }
    public ToolAuditRecord? TerminalRecord { get; private set; }

    public async Task RecordAdmissionAsync(ToolExecutionRequest request)
    {
        try
        {
            AdmissionRecord = new ToolAuditRecord(Guid.NewGuid(), _attemptId, request.Identity.ExecutionId,
                request.Invocation.Request.InvocationId, request.Invocation.Registration, request.ApprovalRequestId,
                policy.Clock.GetUtcNow(), ToolAuditEventKind.Admitted, ToolExecutionAdmissionReason.None);
            AdmissionWrite = await AppendAsync(AdmissionRecord).ConfigureAwait(false);
        }
        catch (Exception)
        {
            AdmissionWrite = ToolAuditWriteStatus.Failed;
        }
    }

    public async Task RecordTerminalAsync(ToolExecutionEvidence evidence)
    {
        try
        {
            var outcome = new ToolAuditOutcome(evidence.HandlerInvoked, evidence.HandlerCompletion,
                evidence.HandlerReportedStatus, evidence.OutputValidationApplicable, evidence.OutputValidationSucceeded,
                evidence.FinalStatus, evidence.ErrorKind, evidence.CleanupErrorKind, evidence.Elapsed,
                evidence.SideEffectsMayHaveOccurred);
            TerminalRecord = new ToolAuditRecord(Guid.NewGuid(), _attemptId, evidence.ExecutionId,
                evidence.InvocationId, evidence.Registration, evidence.ApprovalRequestId, policy.Clock.GetUtcNow(),
                ToolAuditEventKind.Completed, evidence.AdmissionReason, outcome);
            TerminalWrite = await AppendAsync(TerminalRecord).ConfigureAwait(false);
        }
        catch (Exception)
        {
            TerminalWrite = ToolAuditWriteStatus.Failed;
        }
    }

    public ToolAuditPersistenceResult Snapshot() => new(AdmissionWrite, TerminalWrite, AdmissionRecord, TerminalRecord);

    private async Task<ToolAuditWriteStatus> AppendAsync(ToolAuditRecord record)
    {
        var clock = policy.Clock;
        var deadline = policy.WriteDeadline!.Value;
        var started = clock.GetTimestamp();
        using var source = new CancellationTokenSource();
        var cancellation = new ToolDeadlineCancellation(source);
        ITimer? timer = null;
        var status = ToolAuditWriteStatus.Failed;
        try
        {
            timer = clock.CreateTimer(static state => ((ToolDeadlineCancellation)state!).Signal(),
                cancellation, deadline, Timeout.InfiniteTimeSpan);
            if (!source.IsCancellationRequested && clock.GetElapsedTime(started) < deadline)
            {
                // A timed-out append still owns its attempt until the store has settled.
                var outcome = await policy.Store!.AppendAsync(record, source.Token).ConfigureAwait(false);
                if (outcome is ToolAuditAppendOutcome.Inserted or ToolAuditAppendOutcome.AlreadyRecorded)
                {
                    status = ToolAuditWriteStatus.Persisted;
                }
            }
        }
        catch (Exception)
        {
            status = ToolAuditWriteStatus.Failed;
        }
        finally
        {
            try
            {
                if (timer is not null)
                {
                    await timer.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                status = ToolAuditWriteStatus.Failed;
            }
            await cancellation.StopAsync().ConfigureAwait(false);
        }

        return source.IsCancellationRequested || clock.GetElapsedTime(started) >= deadline
            ? ToolAuditWriteStatus.TimedOut : status;
    }
}
