using LocalAI.Core.Tools;
using Microsoft.EntityFrameworkCore;

namespace LocalAI.Storage;

public sealed partial class SqliteConversationStore : IToolExecutionAuditStore
{
    public async Task<ToolAuditAppendOutcome> AppendAsync(ToolAuditRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = CreateContext();
            var related = await context.ToolAuditEvents.AsNoTracking()
                .Where(item => item.RecordId == record.RecordId || item.AttemptId == record.AttemptId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var sameRecord = related.SingleOrDefault(item => item.RecordId == record.RecordId);
            if (sameRecord is not null)
            {
                if (sameRecord.ToRecord() == record)
                {
                    return ToolAuditAppendOutcome.AlreadyRecorded;
                }
                throw new ToolAuditConflictException();
            }

            var admission = related.SingleOrDefault(item => item.Kind == ToolAuditEventKind.Admitted);
            if (related.Any(item => item.Kind != ToolAuditEventKind.Admitted) ||
                (admission is null && record.Kind == ToolAuditEventKind.Interrupted) ||
                (admission is not null &&
                    (record.Kind == ToolAuditEventKind.Admitted || !admission.MatchesAttempt(record) ||
                     record.AdmissionReason is not (ToolExecutionAdmissionReason.None or ToolExecutionAdmissionReason.RequiredAuditUnavailable))))
            {
                throw new ToolAuditConflictException();
            }

            context.ToolAuditEvents.Add(ToolAuditEntity.FromRecord(record));
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ToolAuditAppendOutcome.Inserted;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<ToolAuditPage> QueryAsync(ToolAuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var operation = EnterOperation();
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var context = CreateContext();
        var events = context.ToolAuditEvents.AsNoTracking().Where(item => item.Sequence > query.AfterSequence);
        if (query.ExecutionId is Guid executionId)
        {
            events = events.Where(item => item.ExecutionId == executionId);
        }
        if (query.ToolId is string toolId)
        {
            events = events.Where(item => item.ToolId == toolId);
        }
        if (query.Registration is ToolRegistrationIdentity registration)
        {
            events = events.Where(item => item.RegistryId == registration.RegistryId &&
                item.RegistrationId == registration.RegistrationId && item.ToolId == registration.ToolId);
        }
        if (query.FinalStatus is ToolExecutionStatus status)
        {
            events = events.Where(item => item.FinalStatus == status);
        }
        if (query.Kind is ToolAuditEventKind kind)
        {
            events = events.Where(item => item.Kind == kind);
        }
        if (query.FromUtc is DateTimeOffset from)
        {
            events = events.Where(item => item.EventUtcTicks >= from.UtcTicks);
        }
        if (query.UntilUtc is DateTimeOffset until)
        {
            events = events.Where(item => item.EventUtcTicks < until.UtcTicks);
        }
        var rows = await events.OrderBy(item => item.Sequence).Take(query.PageSize + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var next = rows.Count > query.PageSize ? rows[query.PageSize - 1].Sequence : (long?)null;
        return new ToolAuditPage(rows.Take(query.PageSize).Select(item => item.ToRecord()), next);
    }

    private static async Task RecoverAbandonedToolAttemptsAsync(ConversationDbContext context, CancellationToken cancellationToken)
    {
        // Initialization holds exclusive database ownership. No handler can write to this
        // store before recovery finishes. Each batch atomically appends terminal events.
        var recoveredAt = DateTimeOffset.UtcNow;
        while (true)
        {
            var open = await context.ToolAuditEvents.AsNoTracking()
                .Where(item => item.Kind == ToolAuditEventKind.Admitted &&
                    !context.ToolAuditEvents.Any(terminal => terminal.AttemptId == item.AttemptId &&
                        terminal.Kind != ToolAuditEventKind.Admitted))
                .OrderBy(item => item.Sequence).Take(ToolAuditQuery.MaximumPageSize)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (open.Count == 0)
            {
                return;
            }
            foreach (var item in open)
            {
                var admission = item.ToRecord();
                context.ToolAuditEvents.Add(ToolAuditEntity.FromRecord(new ToolAuditRecord(
                    Guid.NewGuid(), admission.AttemptId, admission.ExecutionId, admission.InvocationId, admission.Registration,
                    admission.ApprovalRequestId, recoveredAt, ToolAuditEventKind.Interrupted, ToolExecutionAdmissionReason.None)));
            }
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            context.ChangeTracker.Clear();
        }
    }
}

internal sealed class ToolAuditEntity
{
    public long Sequence { get; set; }
    public Guid RecordId { get; set; }
    public Guid AttemptId { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid InvocationId { get; set; }
    public Guid RegistryId { get; set; }
    public Guid RegistrationId { get; set; }
    public string ToolId { get; set; } = string.Empty;
    public Guid? ApprovalRequestId { get; set; }
    public long EventUtcTicks { get; set; }
    public ToolAuditEventKind Kind { get; set; }
    public ToolExecutionAdmissionReason AdmissionReason { get; set; }
    public bool? HandlerInvoked { get; set; }
    public ToolHandlerCompletionStatus? HandlerCompletion { get; set; }
    public ToolInvocationStatus? HandlerReportedStatus { get; set; }
    public bool? OutputValidationApplicable { get; set; }
    public bool? OutputValidationSucceeded { get; set; }
    public ToolExecutionStatus? FinalStatus { get; set; }
    public ToolExecutionErrorKind? ErrorKind { get; set; }
    public ToolExecutionErrorKind? CleanupErrorKind { get; set; }
    public long? ElapsedTicks { get; set; }
    public bool SideEffectsMayHaveOccurred { get; set; }

    internal ToolRegistrationIdentity Registration => new(RegistryId, RegistrationId, ToolId);

    internal bool MatchesAttempt(ToolAuditRecord record) =>
        ExecutionId == record.ExecutionId && InvocationId == record.InvocationId &&
        Registration == record.Registration && ApprovalRequestId == record.ApprovalRequestId;

    internal static ToolAuditEntity FromRecord(ToolAuditRecord record) => new()
    {
        RecordId = record.RecordId,
        AttemptId = record.AttemptId,
        ExecutionId = record.ExecutionId,
        InvocationId = record.InvocationId,
        RegistryId = record.Registration.RegistryId,
        RegistrationId = record.Registration.RegistrationId,
        ToolId = record.Registration.ToolId,
        ApprovalRequestId = record.ApprovalRequestId,
        EventUtcTicks = record.EventAtUtc.UtcTicks,
        Kind = record.Kind,
        AdmissionReason = record.AdmissionReason,
        HandlerInvoked = record.Outcome?.HandlerInvoked,
        HandlerCompletion = record.Outcome?.HandlerCompletion,
        HandlerReportedStatus = record.Outcome?.HandlerReportedStatus,
        OutputValidationApplicable = record.Outcome?.OutputValidationApplicable,
        OutputValidationSucceeded = record.Outcome?.OutputValidationSucceeded,
        FinalStatus = record.Outcome?.FinalStatus,
        ErrorKind = record.Outcome?.ErrorKind,
        CleanupErrorKind = record.Outcome?.CleanupErrorKind,
        ElapsedTicks = record.Outcome?.Elapsed.Ticks,
        SideEffectsMayHaveOccurred = record.SideEffectsMayHaveOccurred
    };

    internal ToolAuditRecord ToRecord()
    {
        if (Kind == ToolAuditEventKind.Completed)
        {
            if (HandlerInvoked is null || HandlerCompletion is null || OutputValidationApplicable is null ||
                OutputValidationSucceeded is null || FinalStatus is null || ElapsedTicks is null)
            {
                throw new InvalidDataException("Stored terminal audit evidence is incomplete.");
            }
        }
        else if (HandlerInvoked is not null || HandlerCompletion is not null || HandlerReportedStatus is not null ||
            OutputValidationApplicable is not null || OutputValidationSucceeded is not null || FinalStatus is not null ||
            ErrorKind is not null || CleanupErrorKind is not null || ElapsedTicks is not null || !SideEffectsMayHaveOccurred)
        {
            throw new InvalidDataException("Stored admission or interruption audit evidence is inconsistent.");
        }

        var outcome = Kind == ToolAuditEventKind.Completed
            ? new ToolAuditOutcome(HandlerInvoked!.Value, HandlerCompletion!.Value, HandlerReportedStatus,
                OutputValidationApplicable!.Value, OutputValidationSucceeded!.Value, FinalStatus!.Value,
                ErrorKind, CleanupErrorKind, TimeSpan.FromTicks(ElapsedTicks!.Value), SideEffectsMayHaveOccurred)
            : null;
        return new ToolAuditRecord(RecordId, AttemptId, ExecutionId, InvocationId, Registration, ApprovalRequestId,
            new DateTimeOffset(EventUtcTicks, TimeSpan.Zero), Kind, AdmissionReason, outcome);
    }
}
