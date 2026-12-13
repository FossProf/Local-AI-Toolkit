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
        if (outcome is not null &&
            (!Enum.IsDefined(outcome.HandlerCompletion) || !Enum.IsDefined(outcome.FinalStatus) ||
             !IsDefined(outcome.HandlerReportedStatus) || !IsDefined(outcome.ErrorKind) || !IsDefined(outcome.CleanupErrorKind) ||
             outcome.Elapsed < TimeSpan.Zero))
        {
            throw new ArgumentException("Audit outcome contains an invalid value.", nameof(outcome));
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

    private static bool IsDefined<T>(T? value) where T : struct, Enum =>
        value is null || Enum.IsDefined(value.Value);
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

/// <summary>Appends an immutable event durably before reporting success, or recognizes an exact retry.</summary>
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
    Failed
}

public sealed record ToolAuditedExecutionResult(
    ToolExecutionResult Execution,
    ToolAuditWriteStatus AdmissionWrite,
    ToolAuditWriteStatus TerminalWrite,
    ToolAuditRecord? TerminalRecord);

internal sealed class ToolExecutionAuditAttempt(IToolExecutionAuditStore store, TimeProvider clock)
{
    private readonly Guid _attemptId = Guid.NewGuid();

    public ToolAuditWriteStatus AdmissionWrite { get; private set; }
    public ToolAuditWriteStatus TerminalWrite { get; private set; }
    public ToolAuditRecord? TerminalRecord { get; private set; }

    public async Task RecordAdmissionAsync(ToolExecutionRequest request)
    {
        try
        {
            var record = new ToolAuditRecord(Guid.NewGuid(), _attemptId, request.Identity.ExecutionId,
                request.Invocation.Request.InvocationId, request.Invocation.Registration, request.ApprovalRequestId,
                clock.GetUtcNow(), ToolAuditEventKind.Admitted, ToolExecutionAdmissionReason.None);
            await AppendAsync(record).ConfigureAwait(false);
            AdmissionWrite = ToolAuditWriteStatus.Persisted;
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
                evidence.InvocationId, evidence.Registration, evidence.ApprovalRequestId, clock.GetUtcNow(),
                ToolAuditEventKind.Completed, evidence.AdmissionReason, outcome);
            await AppendAsync(TerminalRecord).ConfigureAwait(false);
            TerminalWrite = ToolAuditWriteStatus.Persisted;
        }
        catch (Exception)
        {
            TerminalWrite = ToolAuditWriteStatus.Failed;
        }
    }

    private async Task AppendAsync(ToolAuditRecord record)
    {
        // Caller cancellation must not erase an audit event.
        var outcome = await store.AppendAsync(record, CancellationToken.None).ConfigureAwait(false);
        if (outcome is not (ToolAuditAppendOutcome.Inserted or ToolAuditAppendOutcome.AlreadyRecorded))
        {
            throw new InvalidOperationException("The audit store did not confirm the append.");
        }
    }
}
