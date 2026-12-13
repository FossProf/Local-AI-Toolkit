using LocalAI.Core.Conversation;
using LocalAI.Core.Persistence;
using LocalAI.Core.Tools;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace LocalAI.Storage.Tests;

public sealed class SqliteToolExecutionAuditTests : IDisposable
{
    private static readonly DateTimeOffset EventTime = new(2026, 12, 12, 14, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private static readonly string[] AuditColumns =
    [
        "AdmissionReason", "ApprovalRequestId", "AttemptId", "CleanupErrorKind", "ElapsedTicks", "ErrorKind",
        "EventUtcTicks", "ExecutionId", "FinalStatus", "HandlerCompletion", "HandlerInvoked",
        "HandlerReportedStatus", "InvocationId", "Kind", "OutputValidationApplicable", "OutputValidationSucceeded",
        "RecordId", "RegistrationId", "RegistryId", "Sequence", "SideEffectsMayHaveOccurred", "ToolId"
    ];
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "localai-audit-tests", Guid.NewGuid().ToString("N"));
    private string DatabasePath => Path.Combine(_directory, "audit.db");

    [Fact]
    public async Task AdditiveMigrationPreservesConversationTurnAndProfile()
    {
        Directory.CreateDirectory(_directory);
        var options = new DbContextOptionsBuilder<ConversationDbContext>().UseSqlite(ConnectionString()).Options;
        var profileId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        const string legacyOptions = "{}";
        await using (var legacy = new ConversationDbContext(options))
        {
            await legacy.GetService<IMigrator>().MigrateAsync("20261209120000_AddAiProfiles");
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO AiProfiles (Id,Name,OptionsJson,CreatedAtUtc,UpdatedAtUtc,Revision,IsDefault)
                VALUES ({profileId},'Legacy profile',{legacyOptions},{EventTime},{EventTime},3,1)
                """);
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Conversations (Id,Title,CreatedAtUtc,UpdatedAtUtc,Revision,ProfileId,ProfileRevision)
                VALUES ({conversationId},'Legacy conversation',{EventTime},{EventTime},4,{profileId},3)
                """);
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Turns (Id,ConversationId,Sequence,UserMessage,AssistantMessage,Outcome,CreatedAtUtc,CompletedAtUtc)
                VALUES ({Guid.NewGuid()},{conversationId},1,'legacy question','legacy answer','Completed',{EventTime},{EventTime})
                """);
            Assert.DoesNotContain("20261212170000_AddToolExecutionAudit", await legacy.Database.GetAppliedMigrationsAsync());
        }

        using var store = OpenStore();
        Assert.Empty((await store.QueryAsync(new())).Records);
        var conversation = await store.GetConversationAsync(conversationId);
        Assert.Equal("Legacy conversation", conversation.Title);
        Assert.Equal(4, conversation.Revision);
        Assert.Equal(profileId, conversation.ProfileId);
        Assert.Equal(3, conversation.ProfileRevision);
        var turn = Assert.Single(conversation.Turns);
        Assert.Equal("legacy question", turn.UserMessage);
        Assert.Equal("legacy answer", turn.AssistantMessage);
        Assert.Equal(ConversationTurnOutcome.Completed, turn.Outcome);
        Assert.Equal("Legacy profile", (await store.GetDefaultProfileAsync()).Name);
        await using var migrated = new ConversationDbContext(options);
        Assert.Contains("20261212170000_AddToolExecutionAudit", await migrated.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task SuccessfulApprovedExecutionWritesAdmissionBeforeHandlerAndRestoresAfterRestart()
    {
        using var store = OpenStore();
        var setup = CreateExecution(store, async (invocation, token) =>
        {
            var admission = Assert.Single((await store.QueryAsync(new(kind: ToolAuditEventKind.Admitted), token)).Records);
            Assert.Null(admission.Outcome);
            return Success(invocation);
        }, ToolRiskClassification.Modification);

        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);
        Assert.Equal(ToolExecutionStatus.Succeeded, result.Execution.Status);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.TerminalWrite);
        Assert.Equal(setup.Request.ApprovalRequestId, result.Execution.AuditEvidence.ApprovalRequestId);
        Assert.True(setup.Approvals.Get(setup.Request.ApprovalRequestId!.Value)!.IsConsumed);
        var before = (await store.QueryAsync(new())).Records;
        var admission = before[0];
        var terminal = before[1];
        Assert.Equal(2, before.Count);
        Assert.Equal(ToolAuditEventKind.Admitted, admission.Kind);
        Assert.Equal(result.TerminalRecord, terminal);
        Assert.All(before, item =>
        {
            Assert.Equal(admission.AttemptId, item.AttemptId);
            Assert.Equal(setup.Request.ApprovalRequestId, item.ApprovalRequestId);
            Assert.Equal(setup.Request.Identity.ExecutionId, item.ExecutionId);
            Assert.Equal(setup.Request.Invocation.Request.InvocationId, item.InvocationId);
            Assert.Equal(setup.Request.Invocation.Registration, item.Registration);
            Assert.Equal(EventTime, item.EventAtUtc);
            Assert.Equal(TimeSpan.Zero, item.EventAtUtc.Offset);
        });
        Assert.NotEqual(admission.RecordId, terminal.RecordId);
        Assert.Equal(ToolHandlerCompletionStatus.Returned, terminal.Outcome!.HandlerCompletion);
        Assert.Equal(ToolInvocationStatus.Succeeded, terminal.Outcome.HandlerReportedStatus);
        Assert.True(terminal.Outcome.OutputValidationApplicable);
        Assert.True(terminal.Outcome.OutputValidationSucceeded);
        Assert.True(terminal.SideEffectsMayHaveOccurred);
        Assert.Equal(result.Execution.Elapsed, terminal.Outcome.Elapsed);
        store.Dispose();

        using var restarted = OpenStore();
        var restored = await restarted.QueryAsync(new(executionId: setup.Request.Identity.ExecutionId));
        Assert.Equal(before, restored.Records);
    }

    [Fact]
    public async Task ReplayRejectionIsItsOwnAuditedAttemptWithoutAnotherAdmission()
    {
        using var store = OpenStore();
        var setup = CreateExecution(store, (invocation, _) => Task.FromResult(Success(invocation)));
        var success = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);
        var rejected = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);

        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected, rejected.Execution.AdmissionReason);
        Assert.Equal(ToolAuditWriteStatus.NotAttempted, rejected.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, rejected.TerminalWrite);
        var records = (await store.QueryAsync(new(executionId: setup.Request.Identity.ExecutionId))).Records;
        Assert.Equal(3, records.Count);
        Assert.Equal(success.TerminalRecord, records[1]);
        Assert.Equal(rejected.TerminalRecord, records[2]);
        Assert.NotEqual(records[1].AttemptId, records[2].AttemptId);
        Assert.Equal(ToolExecutionStatus.Rejected, records[2].Outcome!.FinalStatus);
        Assert.False(records[2].SideEffectsMayHaveOccurred);
        Assert.Equal(ToolHandlerCompletionStatus.NotInvoked, records[2].Outcome!.HandlerCompletion);
    }

    [Theory]
    [InlineData(false, ToolExecutionStatus.Cancelled, ToolExecutionErrorKind.Cancellation)]
    [InlineData(true, ToolExecutionStatus.TimedOut, ToolExecutionErrorKind.Timeout)]
    public async Task CancellationAndDeadlinePersistActualHandlerCompletion(
        bool timeout, ToolExecutionStatus status, ToolExecutionErrorKind errorKind)
    {
        using var store = OpenStore();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new AuditClock();
        var setup = CreateExecution(store, async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token).WaitAsync(WaitLimit, CancellationToken.None);
            throw new InvalidOperationException("Handler should have been cancelled.");
        }, clock: clock);

        var execution = setup.Coordinator.ExecuteAuditedAsync(setup.Request, cancellation.Token);
        await started.Task.WaitAsync(WaitLimit);
        if (timeout)
        {
            await Task.Run(() => clock.Fire(setup.Request.Deadline)).WaitAsync(WaitLimit);
        }
        else
        {
            cancellation.Cancel();
        }
        var result = await execution.WaitAsync(WaitLimit);

        var row = Assert.Single((await store.QueryAsync(new(finalStatus: status))).Records);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.TerminalWrite);
        Assert.Equal(result.TerminalRecord, row);
        Assert.Equal(status, row.Outcome!.FinalStatus);
        Assert.Equal(errorKind, row.Outcome.ErrorKind);
        Assert.Equal(ToolHandlerCompletionStatus.CancellationException, row.Outcome.HandlerCompletion);
        Assert.True(row.SideEffectsMayHaveOccurred);
    }

    [Fact]
    public async Task FailedHandlerEvidenceAndPrivacyUseOnlyAllowlistedSqliteColumns()
    {
        using var store = OpenStore();
        var thrown = CreateExecution(store, (_, _) => throw new InvalidOperationException("PRIVATE_EXCEPTION"));
        var reported = CreateExecution(store, (invocation, _) => Task.FromResult(new ToolInvocationResult(
            invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Failed,
            """{"value":"PRIVATE_FAILED_OUTPUT"}""",
            new ToolInvocationError(ToolErrorCode.Failed, "PRIVATE_MESSAGE", ["PRIVATE_DIAGNOSTIC"]))));
        var success = CreateExecution(store, (invocation, _) => Task.FromResult(Success(invocation)));
        var fault = await thrown.Coordinator.ExecuteAuditedAsync(thrown.Request);
        var returned = await reported.Coordinator.ExecuteAuditedAsync(reported.Request);
        var succeeded = await success.Coordinator.ExecuteAuditedAsync(success.Request);

        Assert.Equal(ToolHandlerCompletionStatus.Faulted, fault.TerminalRecord!.Outcome!.HandlerCompletion);
        Assert.Equal(ToolExecutionErrorKind.HandlerFailure, fault.TerminalRecord.Outcome.ErrorKind);
        Assert.Equal(ToolInvocationStatus.Failed, returned.TerminalRecord!.Outcome!.HandlerReportedStatus);
        Assert.Equal(ToolExecutionStatus.Failed, returned.TerminalRecord.Outcome.FinalStatus);
        Assert.Contains("PRIVATE_SUCCESS_OUTPUT", succeeded.Execution.HandlerResult!.OutputJson, StringComparison.Ordinal);
        Assert.Equal(2, (await store.QueryAsync(new(finalStatus: ToolExecutionStatus.Failed))).Records.Count);
        await using var connection = new SqliteConnection(ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM ToolAuditEvents ORDER BY Sequence";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.Equal(AuditColumns, Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).Order(StringComparer.Ordinal));
        var count = 0;
        while (await reader.ReadAsync())
        {
            count++;
            for (var index = 0; index < reader.FieldCount; index++)
            {
                if (reader.GetValue(index) is string value)
                {
                    Assert.DoesNotContain("PRIVATE", value, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        Assert.Equal(6, count);
    }

    [Fact]
    public async Task CleanupFailurePersistsTypedCodeWithoutRewritingSuccessfulExecution()
    {
        using var store = OpenStore();
        var clock = new AuditClock { FailTimerDisposal = true };
        var setup = CreateExecution(store, (invocation, _) => Task.FromResult(Success(invocation)), clock: clock);
        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);

        var terminal = Assert.Single((await store.QueryAsync(new(kind: ToolAuditEventKind.Completed))).Records);
        Assert.Equal(ToolExecutionStatus.Succeeded, terminal.Outcome!.FinalStatus);
        Assert.Null(terminal.Outcome.ErrorKind);
        Assert.Equal(ToolExecutionErrorKind.HandlerFailure, terminal.Outcome.CleanupErrorKind);
        Assert.Equal(result.TerminalRecord, terminal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsyncEnforcesRequiredAdmissionAndReconcilesAmbiguousAcknowledgment(bool failAfterCommit)
    {
        using var store = OpenStore();
        var calls = 0;
        var audit = new FaultingStore(store, ToolAuditEventKind.Admitted, failAfterCommit);
        var setup = CreateExecution(audit, (invocation, _) =>
        {
            calls++;
            return Task.FromResult(Success(invocation));
        }, ToolRiskClassification.Modification);
        var result = await setup.Coordinator.ExecuteAsync(setup.Request);
        var persistence = Assert.IsType<ToolAuditPersistenceResult>(result.AuditPersistence);

        Assert.Equal(0, calls);
        Assert.Equal(ToolExecutionAdmissionReason.RequiredAuditUnavailable, result.AdmissionReason);
        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.False(result.SideEffectsMayHaveOccurred);
        Assert.Equal(ToolAuditWriteStatus.Failed, persistence.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, persistence.TerminalWrite);
        Assert.True(setup.Approvals.Get(setup.Request.ApprovalRequestId!.Value)!.IsConsumed);
        var admission = Assert.IsType<ToolAuditRecord>(persistence.AdmissionRecord);
        var terminal = Assert.IsType<ToolAuditRecord>(persistence.TerminalRecord);
        Assert.Equal(admission.AttemptId, terminal.AttemptId);
        if (failAfterCommit)
        {
            Assert.Equal(ToolAuditAppendOutcome.AlreadyRecorded, await store.AppendAsync(admission));
            Assert.Equal(new[] { admission, terminal }, (await store.QueryAsync(new())).Records);
        }
        else
        {
            await Assert.ThrowsAsync<ToolAuditConflictException>(() => store.AppendAsync(admission));
            Assert.Equal(terminal, Assert.Single((await store.QueryAsync(new())).Records));
        }
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected, (await setup.Coordinator.ExecuteAuditedAsync(setup.Request)).Execution.AdmissionReason);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task AlternateCoordinatorUsesTheSameTrustedStoreAndFailsClosed()
    {
        using var store = OpenStore();
        var setup = CreateExecution(new FaultingStore(store, ToolAuditEventKind.Admitted),
            (_, _) => throw new InvalidOperationException("The handler must not run."),
            ToolRiskClassification.Modification);
        var alternate = new ToolExecutionCoordinator(setup.Registry, setup.Handlers, setup.Approvals, setup.Authority, new AuditClock());

        var result = await alternate.ExecuteAuditedAsync(setup.Request).WaitAsync(WaitLimit);

        Assert.Equal(ToolExecutionAdmissionReason.RequiredAuditUnavailable, result.Execution.AdmissionReason);
        Assert.False(result.Execution.HandlerInvoked);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.AdmissionWrite);
        Assert.Equal(result.TerminalRecord, Assert.Single((await store.QueryAsync(new())).Records));
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected,
            (await setup.Coordinator.ExecuteAsync(setup.Request).WaitAsync(WaitLimit)).AdmissionReason);
    }

    [Fact]
    public async Task CooperativeAuditDeadlineCancelsWriteAndBlocksModification()
    {
        using var store = OpenStore();
        var auditClock = new AuditClock();
        var writeDeadline = TimeSpan.FromSeconds(2);
        var entered = NewSignal<CancellationToken>();
        var audit = new DelegatingStore(store, async (record, token) =>
        {
            if (record.Kind == ToolAuditEventKind.Admitted)
            {
                var cancelled = NewSignal<bool>();
                using var registration = token.Register(() => cancelled.TrySetResult(true));
                entered.SetResult(token);
                await cancelled.Task.WaitAsync(WaitLimit, CancellationToken.None);
                token.ThrowIfCancellationRequested();
            }
            return await store.AppendAsync(record, token);
        });
        var setup = CreateExecution(audit, (_, _) => throw new InvalidOperationException("The handler must not run."),
            ToolRiskClassification.Modification, auditClock: auditClock, writeDeadline: writeDeadline);

        var execution = setup.Coordinator.ExecuteAsync(setup.Request);
        var token = await entered.Task.WaitAsync(WaitLimit);
        Assert.Equal(writeDeadline, auditClock.DueTime);
        Assert.False(token.IsCancellationRequested);
        await Task.Run(() => auditClock.Fire(writeDeadline)).WaitAsync(WaitLimit);
        var result = await execution.WaitAsync(WaitLimit);

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.RequiredAuditUnavailable, result.AdmissionReason);
        Assert.False(result.HandlerInvoked);
        Assert.Equal(ToolAuditWriteStatus.TimedOut, result.AuditPersistence!.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.AuditPersistence.TerminalWrite);
        Assert.Equal(result.AuditPersistence.TerminalRecord, Assert.Single((await store.QueryAsync(new())).Records));
    }

    [Fact]
    public async Task ConfirmationAtTheMonotonicDeadlineIsTooLateToAuthorizeModification()
    {
        using var store = OpenStore();
        var auditClock = new AuditClock();
        var writeDeadline = TimeSpan.FromSeconds(2);
        var audit = new DelegatingStore(store, async (record, token) =>
        {
            var outcome = await store.AppendAsync(record, token);
            if (record.Kind == ToolAuditEventKind.Admitted)
            {
                auditClock.Advance(writeDeadline);
            }
            return outcome;
        });
        var setup = CreateExecution(audit, (_, _) => throw new InvalidOperationException("The handler must not run."),
            ToolRiskClassification.Modification, auditClock: auditClock, writeDeadline: writeDeadline);

        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request).WaitAsync(WaitLimit);
        Assert.Equal(ToolExecutionAdmissionReason.RequiredAuditUnavailable, result.Execution.AdmissionReason);
        Assert.False(result.Execution.HandlerInvoked);
        Assert.Equal(ToolAuditWriteStatus.TimedOut, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.TerminalWrite);
        Assert.Equal(ToolAuditAppendOutcome.AlreadyRecorded, await store.AppendAsync(result.AdmissionRecord!));
    }

    [Fact]
    public async Task StoreCancellationBeforeTheDeadlineIsAWriteFailure()
    {
        using var store = OpenStore();
        var audit = new DelegatingStore(store, (record, token) => record.Kind == ToolAuditEventKind.Admitted
            ? Task.FromCanceled<ToolAuditAppendOutcome>(new CancellationToken(true))
            : store.AppendAsync(record, token));
        var setup = CreateExecution(audit, (_, _) => throw new InvalidOperationException("The handler must not run."),
            ToolRiskClassification.Modification);

        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request).WaitAsync(WaitLimit);
        Assert.Equal(ToolExecutionAdmissionReason.RequiredAuditUnavailable, result.Execution.AdmissionReason);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.TerminalWrite);
    }

    [Fact]
    public async Task CallerCancellationDoesNotCancelAnOutstandingAdmissionWrite()
    {
        using var store = OpenStore();
        using var caller = new CancellationTokenSource();
        var entered = NewSignal<CancellationToken>();
        var release = NewSignal<bool>();
        var audit = new DelegatingStore(store, async (record, token) =>
        {
            if (record.Kind == ToolAuditEventKind.Admitted)
            {
                entered.SetResult(token);
                await release.Task.WaitAsync(WaitLimit, CancellationToken.None);
            }
            return await store.AppendAsync(record, token);
        });
        var setup = CreateExecution(audit, (_, _) => throw new InvalidOperationException("The handler must not run."),
            ToolRiskClassification.Modification);
        var execution = setup.Coordinator.ExecuteAuditedAsync(setup.Request, caller.Token);
        try
        {
            var persistenceToken = await entered.Task.WaitAsync(WaitLimit);
            caller.Cancel();
            Assert.False(persistenceToken.IsCancellationRequested);
            Assert.False(execution.IsCompleted);
        }
        finally
        {
            release.TrySetResult(true);
        }

        var result = await execution.WaitAsync(WaitLimit);
        Assert.Equal(ToolExecutionStatus.Cancelled, result.Execution.Status);
        Assert.Equal(ToolExecutionAdmissionReason.None, result.Execution.AdmissionReason);
        Assert.False(result.Execution.HandlerInvoked);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.TerminalWrite);
        Assert.Equal(new[] { result.AdmissionRecord!, result.TerminalRecord! }, (await store.QueryAsync(new())).Records);
    }

    [Fact]
    public async Task NoncooperativeTerminalWriteRetainsOwnershipThroughLateConfirmation()
    {
        using var store = OpenStore();
        var auditClock = new AuditClock();
        var writeDeadline = TimeSpan.FromSeconds(2);
        var entered = NewSignal<CancellationToken>();
        var release = NewSignal<bool>();
        var calls = 0;
        var audit = new DelegatingStore(store, async (record, token) =>
        {
            if (record.Kind == ToolAuditEventKind.Completed && record.AdmissionReason == ToolExecutionAdmissionReason.None)
            {
                entered.SetResult(token);
                await release.Task.WaitAsync(WaitLimit, CancellationToken.None);
                return await store.AppendAsync(record, CancellationToken.None);
            }
            return await store.AppendAsync(record, token);
        });
        var setup = CreateExecution(audit, (invocation, _) =>
        {
            calls++;
            return Task.FromResult(Success(invocation));
        }, auditClock: auditClock, writeDeadline: writeDeadline);
        var execution = setup.Coordinator.ExecuteAsync(setup.Request);
        try
        {
            var token = await entered.Task.WaitAsync(WaitLimit);
            await Task.Run(() => auditClock.Fire(writeDeadline)).WaitAsync(WaitLimit);
            Assert.True(token.IsCancellationRequested);
            Assert.False(execution.IsCompleted);
            var competing = await setup.Coordinator.ExecuteAsync(setup.Request).WaitAsync(WaitLimit);
            Assert.Equal(ToolExecutionAdmissionReason.Busy, competing.AdmissionReason);
            Assert.Equal(ToolAuditWriteStatus.Persisted, competing.AuditPersistence!.TerminalWrite);
        }
        finally
        {
            release.TrySetResult(true);
        }

        var result = await execution.WaitAsync(WaitLimit);
        Assert.Equal(ToolExecutionStatus.Succeeded, result.Status);
        Assert.NotNull(result.HandlerResult);
        Assert.Equal(ToolAuditWriteStatus.TimedOut, result.AuditPersistence!.TerminalWrite);
        Assert.Equal(ToolAuditAppendOutcome.AlreadyRecorded, await store.AppendAsync(result.AuditPersistence.TerminalRecord!));
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected,
            (await setup.Coordinator.ExecuteAsync(setup.Request).WaitAsync(WaitLimit)).AdmissionReason);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task BothFailedWritesCanBeReconciledInOriginalEventOrder()
    {
        using var store = OpenStore();
        var audit = new DelegatingStore(store, (_, _) =>
            Task.FromException<ToolAuditAppendOutcome>(new InvalidOperationException("Synthetic write failure.")));
        var setup = CreateExecution(audit, (_, _) => throw new InvalidOperationException("The handler must not run."),
            ToolRiskClassification.Modification);

        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request).WaitAsync(WaitLimit);
        Assert.False(result.Execution.HandlerInvoked);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.TerminalWrite);
        Assert.Empty((await store.QueryAsync(new())).Records);

        var admission = Assert.IsType<ToolAuditRecord>(result.AdmissionRecord);
        var terminal = Assert.IsType<ToolAuditRecord>(result.TerminalRecord);
        Assert.Equal(ToolAuditAppendOutcome.Inserted, await store.AppendAsync(admission));
        Assert.Equal(ToolAuditAppendOutcome.Inserted, await store.AppendAsync(terminal));
        Assert.Equal(ToolAuditAppendOutcome.AlreadyRecorded, await store.AppendAsync(admission));
        Assert.Equal(ToolAuditAppendOutcome.AlreadyRecorded, await store.AppendAsync(terminal));
        Assert.Equal(new[] { admission, terminal }, (await store.QueryAsync(new())).Records);
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected,
            (await setup.Coordinator.ExecuteAsync(setup.Request).WaitAsync(WaitLimit)).AdmissionReason);
    }

    [Fact]
    public async Task APreviouslyAdmittedAttemptCannotAddAPreAdmissionRejection()
    {
        using var store = OpenStore();
        var seed = SampleRecord();
        var admission = new ToolAuditRecord(Guid.NewGuid(), seed.AttemptId, seed.ExecutionId, seed.InvocationId,
            seed.Registration, null, EventTime, ToolAuditEventKind.Admitted, ToolExecutionAdmissionReason.None);
        var rejection = new ToolAuditRecord(Guid.NewGuid(), seed.AttemptId, seed.ExecutionId, seed.InvocationId,
            seed.Registration, null, EventTime, ToolAuditEventKind.Completed, ToolExecutionAdmissionReason.Busy,
            new ToolAuditOutcome(false, ToolHandlerCompletionStatus.NotInvoked, null, false, true,
                ToolExecutionStatus.Rejected, null, null, TimeSpan.Zero, false));

        await store.AppendAsync(admission);
        await Assert.ThrowsAsync<ToolAuditConflictException>(() => store.AppendAsync(rejection));
        Assert.Equal(admission, Assert.Single((await store.QueryAsync(new())).Records));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalFailureKeepsActualExecutionAndAllowsOnlyIdempotentEvidenceRetry(bool failAfterCommit)
    {
        using var store = OpenStore();
        var calls = 0;
        var audit = new FaultingStore(store, ToolAuditEventKind.Completed, failAfterCommit);
        var setup = CreateExecution(audit, (invocation, _) =>
        {
            calls++;
            return Task.FromResult(Success(invocation));
        }, ToolRiskClassification.Modification);
        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);

        Assert.Equal(ToolExecutionStatus.Succeeded, result.Execution.Status);
        Assert.NotNull(result.Execution.HandlerResult);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.TerminalWrite);
        Assert.Equal(1, calls);
        Assert.Equal(failAfterCommit ? ToolAuditAppendOutcome.AlreadyRecorded : ToolAuditAppendOutcome.Inserted,
            await store.AppendAsync(result.TerminalRecord!));
        Assert.Equal(ToolAuditAppendOutcome.AlreadyRecorded, await store.AppendAsync(result.TerminalRecord!));
        Assert.Equal(2, (await store.QueryAsync(new())).Records.Count);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ReadOnlyAdmissionFailureStillRecordsTerminalOutcome()
    {
        using var store = OpenStore();
        var setup = CreateExecution(new FaultingStore(store, ToolAuditEventKind.Admitted),
            (invocation, _) => Task.FromResult(Success(invocation)));
        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);

        Assert.Equal(ToolExecutionStatus.Succeeded, result.Execution.Status);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.AdmissionWrite);
        Assert.Equal(ToolAuditWriteStatus.Persisted, result.TerminalWrite);
        Assert.Equal(result.TerminalRecord, Assert.Single((await store.QueryAsync(new())).Records));
    }

    [Fact]
    public async Task RestartAppendsOneInterruptedEventForAnUnfinishedAdmittedExecution()
    {
        using var store = OpenStore();
        var setup = CreateExecution(new FaultingStore(store, ToolAuditEventKind.Completed),
            (invocation, _) => Task.FromResult(Success(invocation)));
        var result = await setup.Coordinator.ExecuteAuditedAsync(setup.Request);
        Assert.Equal(ToolAuditWriteStatus.Failed, result.TerminalWrite);
        var admitted = Assert.Single((await store.QueryAsync(new())).Records);
        Assert.Equal(ToolAuditEventKind.Admitted, admitted.Kind);
        using (var competing = OpenStore())
        {
            await Assert.ThrowsAsync<ConversationOwnershipException>(() => competing.QueryAsync(new()));
        }
        Assert.Single((await store.QueryAsync(new())).Records);
        store.Dispose();

        using var restarted = OpenStore();
        var recovered = (await restarted.QueryAsync(new())).Records;
        Assert.Equal(2, recovered.Count);
        Assert.Equal(admitted, recovered[0]);
        Assert.Equal(ToolAuditEventKind.Interrupted, recovered[1].Kind);
        Assert.Equal(admitted.AttemptId, recovered[1].AttemptId);
        Assert.Equal(admitted.ExecutionId, recovered[1].ExecutionId);
        Assert.NotEqual(admitted.RecordId, recovered[1].RecordId);
        Assert.True(recovered[1].SideEffectsMayHaveOccurred);
        Assert.Null(recovered[1].Outcome);
        await Assert.ThrowsAsync<ToolAuditConflictException>(() => restarted.AppendAsync(result.TerminalRecord!));
        restarted.Dispose();
        using var reopened = OpenStore();
        Assert.Equal(recovered, (await reopened.QueryAsync(new())).Records);
    }

    [Fact]
    public async Task ConcurrentAppendsAreIdempotentAndConflictingTerminalEventsCannotReplaceEvidence()
    {
        using var store = OpenStore();
        await store.InitializeAsync();
        var terminal = SampleRecord();
        var otherTerminal = new ToolAuditRecord(Guid.NewGuid(), terminal.AttemptId, terminal.ExecutionId, terminal.InvocationId,
            terminal.Registration, terminal.ApprovalRequestId, EventTime.AddMinutes(1), terminal.Kind, terminal.AdmissionReason, terminal.Outcome);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const int contenders = 8;
        var readyCount = 0;
        var appends = Enumerable.Range(0, contenders).Select(_ => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref readyCount) == contenders)
            {
                ready.SetResult();
            }
            await start.Task.WaitAsync(WaitLimit);
            return await store.AppendAsync(terminal);
        })).ToArray();
        try
        {
            await ready.Task.WaitAsync(WaitLimit);
        }
        finally
        {
            start.TrySetResult();
        }
        var outcomes = await Task.WhenAll(appends).WaitAsync(WaitLimit);

        Assert.Single(outcomes, outcome => outcome == ToolAuditAppendOutcome.Inserted);
        Assert.Equal(contenders - 1, outcomes.Count(outcome => outcome == ToolAuditAppendOutcome.AlreadyRecorded));
        await Assert.ThrowsAsync<ToolAuditConflictException>(() => store.AppendAsync(otherTerminal));
        var reusedRecordId = new ToolAuditRecord(terminal.RecordId, Guid.NewGuid(), terminal.ExecutionId, terminal.InvocationId,
            terminal.Registration, terminal.ApprovalRequestId, EventTime, terminal.Kind, terminal.AdmissionReason, terminal.Outcome);
        await Assert.ThrowsAsync<ToolAuditConflictException>(() => store.AppendAsync(reusedRecordId));
        Assert.Equal(terminal, Assert.Single((await store.QueryAsync(new())).Records));
    }

    [Fact]
    public async Task PagesAreBoundedAndStableAcrossEqualTimestampsAndNewAppends()
    {
        using var store = OpenStore();
        var first = SampleRecord();
        var second = SampleRecord();
        var third = SampleRecord();
        await store.AppendAsync(first);
        await store.AppendAsync(second);
        await store.AppendAsync(third);
        var page = await store.QueryAsync(new(pageSize: 2));
        Assert.Equal(new[] { first, second }, page.Records);
        Assert.NotNull(page.NextAfterSequence);

        var fourth = SampleRecord("synthetic.other", EventTime.AddMinutes(-1), ToolExecutionStatus.Cancelled);
        await store.AppendAsync(fourth);
        var remainder = await store.QueryAsync(new(pageSize: 2, afterSequence: page.NextAfterSequence!.Value));
        Assert.Equal(new[] { third, fourth }, remainder.Records);
        Assert.Null(remainder.NextAfterSequence);
        Assert.Equal(second, Assert.Single((await store.QueryAsync(new(executionId: second.ExecutionId))).Records));
        Assert.Equal(second, Assert.Single((await store.QueryAsync(new(registration: second.Registration))).Records));
        Assert.Equal(fourth, Assert.Single((await store.QueryAsync(new(toolId: "synthetic.other"))).Records));
        Assert.Equal(fourth, Assert.Single((await store.QueryAsync(new(finalStatus: ToolExecutionStatus.Cancelled))).Records));
        var offset = EventTime.ToOffset(TimeSpan.FromHours(3));
        var matching = await store.QueryAsync(new(toolId: first.Registration.ToolId, finalStatus: ToolExecutionStatus.Succeeded,
            fromUtc: offset, untilUtc: offset.AddSeconds(1)));
        Assert.Equal(new[] { first, second, third }, matching.Records);
        Assert.Equal(fourth, Assert.Single((await store.QueryAsync(new(untilUtc: offset))).Records));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolAuditQuery(pageSize: ToolAuditQuery.MaximumPageSize + 1));
    }

    public void Dispose()
    {
        using var connection = new SqliteConnection(ConnectionString());
        SqliteConnection.ClearPool(connection);
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private SqliteConversationStore OpenStore() => new(DatabasePath);

    private string ConnectionString() => new SqliteConnectionStringBuilder { DataSource = DatabasePath, ForeignKeys = true }.ToString();

    private static ToolAuditRecord SampleRecord(string toolId = "synthetic.audit", DateTimeOffset? at = null,
        ToolExecutionStatus status = ToolExecutionStatus.Succeeded) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new ToolRegistrationIdentity(Guid.NewGuid(), Guid.NewGuid(), toolId), null, at ?? EventTime,
            ToolAuditEventKind.Completed, ToolExecutionAdmissionReason.None,
            new ToolAuditOutcome(true, ToolHandlerCompletionStatus.Returned,
                status == ToolExecutionStatus.Cancelled ? ToolInvocationStatus.Cancelled : ToolInvocationStatus.Succeeded,
                false, true, status, status == ToolExecutionStatus.Cancelled ? ToolExecutionErrorKind.Cancellation : null,
                null, TimeSpan.FromMilliseconds(1), true));

    private static ToolInvocationResult Success(ValidatedToolInvocation invocation) => new(
        invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded,
        """{"value":"PRIVATE_SUCCESS_OUTPUT"}""");

    private static TaskCompletionSource<T> NewSignal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static ExecutionSetup CreateExecution(
        IToolExecutionAuditStore store,
        Func<ValidatedToolInvocation, CancellationToken, Task<ToolInvocationResult>> handler,
        ToolRiskClassification classification = ToolRiskClassification.ReadOnly, AuditClock? clock = null,
        AuditClock? auditClock = null, TimeSpan? writeDeadline = null)
    {
        clock ??= new AuditClock();
        var registry = new ToolRegistry();
        var registration = registry.Register(new ToolDefinition
        {
            ToolId = "synthetic.audit",
            DisplayName = "Synthetic audit tool",
            Description = "Synthetic execution for audit tests",
            InputSchemaJson = """{"type":"object"}""",
            OutputSchemaJson = """{"type":"object"}""",
            Classification = classification
        });
        var invocation = registry.ValidateInvocation(new ToolInvocationRequest
        {
            ToolId = registration.ToolId,
            InvocationId = Guid.NewGuid(),
            ArgumentsJson = """{"value":"PRIVATE_ARGUMENT"}"""
        });
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(registry, registration, new DelegateHandler(handler));
        var scope = new ToolScopeIdentity("PRIVATE_SCOPE");
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(registration, scope)]);
        var context = new ToolPermissionEvaluationContext(invocation, scope, policy);
        var decision = new ToolPermissionEvaluator().Evaluate(registry, context);
        var approvals = new ToolApprovalCoordinator(clock);
        Guid? approved = null;
        if (classification == ToolRiskClassification.Modification)
        {
            var pending = approvals.CreatePending(registry, context, decision, "PRIVATE_PREVIEW", TimeSpan.FromMinutes(1));
            approved = approvals.Approve(pending.RequestId, registry, context).RequestId;
        }
        var auditPolicy = new ToolExecutionAuditPolicy(store, writeDeadline, auditClock ?? new AuditClock());
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(policy, scope), auditPolicy);
        var coordinator = new ToolExecutionCoordinator(registry, handlers, approvals, authority, clock);
        return new ExecutionSetup(coordinator, new ToolExecutionRequest(invocation, context, decision, approved),
            approvals, registry, handlers, authority);
    }

    private sealed record ExecutionSetup(ToolExecutionCoordinator Coordinator, ToolExecutionRequest Request,
        ToolApprovalCoordinator Approvals, ToolRegistry Registry, ToolHandlerRegistry Handlers, ToolExecutionAuthority Authority);

    private sealed class DelegateHandler(Func<ValidatedToolInvocation, CancellationToken, Task<ToolInvocationResult>> handler) : IToolHandler
    {
        public Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default) =>
            handler(invocation, cancellationToken);
    }

    private sealed class FaultingStore(IToolExecutionAuditStore inner, ToolAuditEventKind failOn, bool failAfterCommit = false) : IToolExecutionAuditStore
    {
        public async Task<ToolAuditAppendOutcome> AppendAsync(ToolAuditRecord record, CancellationToken cancellationToken = default)
        {
            if (record.Kind != failOn)
            {
                return await inner.AppendAsync(record, cancellationToken);
            }
            if (failAfterCommit)
            {
                await inner.AppendAsync(record, cancellationToken);
            }
            throw new InvalidOperationException("PRIVATE_AUDIT_EXCEPTION");
        }

        public Task<ToolAuditPage> QueryAsync(ToolAuditQuery query, CancellationToken cancellationToken = default) =>
            inner.QueryAsync(query, cancellationToken);
    }

    private sealed class DelegatingStore(IToolExecutionAuditStore inner,
        Func<ToolAuditRecord, CancellationToken, Task<ToolAuditAppendOutcome>> append) : IToolExecutionAuditStore
    {
        public Task<ToolAuditAppendOutcome> AppendAsync(ToolAuditRecord record, CancellationToken cancellationToken = default) =>
            append(record, cancellationToken);

        public Task<ToolAuditPage> QueryAsync(ToolAuditQuery query, CancellationToken cancellationToken = default) =>
            inner.QueryAsync(query, cancellationToken);
    }

    private sealed class AuditClock : TimeProvider
    {
        private long _timestamp;
        private TimerCallback? _callback;
        private object? _state;
        public bool FailTimerDisposal { get; init; }
        public TimeSpan DueTime { get; private set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
        public override DateTimeOffset GetUtcNow() => EventTime;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = callback;
            _state = state;
            DueTime = dueTime;
            return new ControlledTimer(FailTimerDisposal);
        }

        public void Fire(TimeSpan amount)
        {
            Advance(amount);
            _callback!(_state);
        }

        public void Advance(TimeSpan amount) => Interlocked.Add(ref _timestamp, amount.Ticks);

        private sealed class ControlledTimer(bool failDisposal) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => failDisposal
                ? ValueTask.FromException(new InvalidOperationException("Synthetic cleanup failure."))
                : ValueTask.CompletedTask;
        }
    }
}
