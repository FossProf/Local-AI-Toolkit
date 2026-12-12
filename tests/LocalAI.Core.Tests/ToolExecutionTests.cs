using LocalAI.Core.Tools;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ToolExecutionTests
{
    [Fact]
    public async Task AllowedReadOnlyHandlerExecutesAndValidatesOutput()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly, "{\"type\":\"object\",\"required\":[\"ok\"]}");
        var handler = new ResultHandler(_ => new ToolInvocationResult(setup.Invocation.Request.InvocationId, setup.Identity.ToolId, ToolInvocationStatus.Succeeded, "{\"ok\":true}"));
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, handler);
        var coordinator = CreateCoordinator(setup, handlers, new ToolApprovalCoordinator());

        var result = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        Assert.Equal(ToolExecutionStatus.Succeeded, result.Status);
        Assert.True(result.HandlerInvoked);
        Assert.True(result.SideEffectsMayHaveOccurred);
        Assert.True(result.OutputValidation.IsValid);
        Assert.Equal(ToolInvocationStatus.Succeeded, result.HandlerReportedStatus);
        Assert.NotNull(result.HandlerResult);
        Assert.Equal(result.Identity.ExecutionId, result.AuditEvidence.ExecutionId);
        Assert.Equal(result.Request.Invocation.Request.InvocationId, result.AuditEvidence.InvocationId);
        Assert.Equal(ToolExecutionStatus.Succeeded, result.AuditEvidence.FinalStatus);
        Assert.True(result.AuditEvidence.OutputValidationSucceeded);
        Assert.True(result.AuditEvidence.SideEffectsMayHaveOccurred);
        var auditNames = typeof(ToolExecutionEvidence).GetProperties().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("Arguments", auditNames);
        Assert.DoesNotContain("OutputJson", auditNames);
        Assert.DoesNotContain("Context", auditNames);
        Assert.DoesNotContain("Diagnostics", auditNames);
        Assert.DoesNotContain("Exception", auditNames);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public void ExecutionEvidenceBoundsDiagnosticsWithoutExposingUntrustedDetails()
    {
        var diagnostics = Enumerable.Repeat(new string('x', ToolExecutionLimits.MaxAggregateDiagnosticCharacters / ToolExecutionLimits.MaxDiagnosticCount), ToolExecutionLimits.MaxDiagnosticCount);
        var error = new ToolExecutionError(ToolExecutionErrorKind.HandlerFailure, "sanitized handler failure", diagnostics);

        Assert.Equal(ToolExecutionLimits.MaxDiagnosticCount, error.Diagnostics.Count);
        Assert.All(error.Diagnostics, item => Assert.Equal(ToolExecutionLimits.MaxAggregateDiagnosticCharacters / ToolExecutionLimits.MaxDiagnosticCount, item.Length));
        Assert.Throws<ArgumentException>(() => new ToolExecutionError(
            ToolExecutionErrorKind.HandlerFailure,
            "sanitized handler failure",
            [new string('x', ToolExecutionLimits.MaxDiagnosticCharacters + 1)]));
        Assert.Throws<ArgumentException>(() => new ToolExecutionError(
            ToolExecutionErrorKind.HandlerFailure,
            "sanitized handler failure",
            Enumerable.Repeat(new string('x', ToolExecutionLimits.MaxDiagnosticCharacters), 9)));
    }

    [Fact]
    public async Task AuditEvidenceProjectionExcludesOperationalAndAuthorizationData()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation =>
            new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{\"secret\":true}")));
        var result = await CreateCoordinator(setup, handlers, new ToolApprovalCoordinator())
            .ExecuteAsync(CreateRequest(setup));

        Assert.Equal(ToolExecutionStatus.Succeeded, result.AuditEvidence.FinalStatus);
        Assert.Equal(setup.Identity, result.AuditEvidence.Registration);
        Assert.NotNull(result.HandlerResult);
        var names = typeof(ToolExecutionEvidence).GetProperties().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("Arguments", names);
        Assert.DoesNotContain("OutputJson", names);
        Assert.DoesNotContain("Context", names);
        Assert.DoesNotContain("Policy", names);
        Assert.DoesNotContain("Diagnostics", names);
        Assert.DoesNotContain("Exception", names);
    }

    [Fact]
    public async Task ModificationRequiresCurrentSingleUseApproval()
    {
        var setup = CreateSetup(ToolRiskClassification.Modification);
        var handlers = new ToolHandlerRegistry();
        var modified = false;
        var handler = new ResultHandler(invocation =>
        {
            modified = true;
            return new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}");
        });
        handlers.Bind(setup.Registry, setup.Identity, handler);
        var approvals = new ToolApprovalCoordinator();
        var coordinator = CreateCoordinator(setup, handlers, approvals);

        var withoutApproval = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));
        var pending = approvals.CreatePending(setup.Registry, setup.Context, setup.Decision, "modify", TimeSpan.FromMinutes(1));
        var approved = approvals.Approve(pending.RequestId, setup.Registry, setup.Context);
        var request = new ToolExecutionRequest(setup.Invocation, setup.Context, approved.PermissionDecision, pending.RequestId);
        var executed = await coordinator.ExecuteAsync(request);
        var replay = await coordinator.ExecuteAsync(request);

        Assert.Equal(ToolExecutionStatus.Rejected, withoutApproval.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ApprovalRequired, withoutApproval.AdmissionReason);
        Assert.Equal(ToolExecutionStatus.Succeeded, executed.Status);
        Assert.Equal(ToolExecutionStatus.Rejected, replay.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected, replay.AdmissionReason);
        Assert.Equal(1, handler.Count);
        Assert.True(modified);
    }

    [Fact]
    public async Task RevokedAndExpiredApprovalsCannotExecute()
    {
        var setup = CreateSetup(ToolRiskClassification.Modification);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var approvals = new ToolApprovalCoordinator();
        var coordinator = CreateCoordinator(setup, handlers, approvals);
        var pending = approvals.CreatePending(setup.Registry, setup.Context, setup.Decision, "modify", TimeSpan.FromMinutes(1));
        var approved = approvals.Approve(pending.RequestId, setup.Registry, setup.Context);
        approvals.Revoke(pending.RequestId);

        var result = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, approved.PermissionDecision, pending.RequestId));

        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ApprovalRevoked, result.AdmissionReason);
    }

    [Theory]
    [InlineData(ToolRiskClassification.Destructive)]
    [InlineData(ToolRiskClassification.SystemExecution)]
    public async Task DestructiveAndSystemExecutionAreAlwaysDenied(ToolRiskClassification classification)
    {
        var setup = CreateSetup(classification);
        var handlers = new ToolHandlerRegistry();
        var handler = new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}"));
        handlers.Bind(setup.Registry, setup.Identity, handler);
        var result = await CreateCoordinator(setup, handlers, new ToolApprovalCoordinator())
            .ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ClassificationDenied, result.AdmissionReason);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task StaleHandlerBindingAndCrossRegistryInvocationAreRejected()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        setup.Registry.Remove(setup.Identity.ToolId);
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var stale = await new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority)
            .ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        var other = CreateSetup(ToolRiskClassification.ReadOnly);
        var cross = await new ToolExecutionCoordinator(other.Registry, handlers, new ToolApprovalCoordinator(), authority)
            .ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        Assert.Equal(ToolExecutionStatus.Rejected, stale.Status);
        Assert.Equal(ToolExecutionAdmissionReason.StaleInvocation, stale.AdmissionReason);
        Assert.Equal(ToolExecutionAdmissionReason.CrossRegistry, cross.AdmissionReason);
    }

    [Fact]
    public async Task CancellationBeforeAndDuringExecutionPreservesOwnership()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handler = new BlockingHandler();
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, handler);
        var coordinator = CreateCoordinator(setup, handlers, new ToolApprovalCoordinator());
        using var before = new CancellationTokenSource();
        before.Cancel();
        var rejected = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision), before.Token);
        using var during = new CancellationTokenSource();
        var running = coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision), during.Token);
        await handler.Started.Task;
        during.Cancel();
        var competing = await coordinator.ExecuteAsync(CreateRequest(setup));
        handler.Release.TrySetResult(null);
        var completed = await running;

        Assert.Equal(ToolExecutionStatus.Cancelled, rejected.Status);
        Assert.False(rejected.HandlerInvoked);
        Assert.Equal(ToolHandlerCompletionStatus.NotInvoked, rejected.HandlerCompletion);
        Assert.Equal(ToolExecutionStatus.Rejected, competing.Status);
        Assert.Equal(ToolExecutionAdmissionReason.Busy, competing.AdmissionReason);
        Assert.Equal(ToolExecutionStatus.Cancelled, completed.Status);
        Assert.Equal(ToolHandlerCompletionStatus.Returned, completed.HandlerCompletion);
    }

    [Fact]
    public async Task HandlerFailureAndMalformedCorrelationAreClassified()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(_ => throw new InvalidOperationException("secret details")));
        var coordinator = CreateCoordinator(setup, handlers, new ToolApprovalCoordinator());
        var failed = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        var malformedSetup = CreateSetup(ToolRiskClassification.ReadOnly);
        var malformedHandlers = new ToolHandlerRegistry();
        malformedHandlers.Bind(malformedSetup.Registry, malformedSetup.Identity, new ResultHandler(invocation => new ToolInvocationResult(Guid.NewGuid(), invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var malformed = await CreateCoordinator(malformedSetup, malformedHandlers, new ToolApprovalCoordinator())
            .ExecuteAsync(CreateRequest(malformedSetup));

        Assert.Equal(ToolExecutionStatus.Failed, failed.Status);
        Assert.Equal(ToolExecutionErrorKind.HandlerFailure, failed.Error!.Kind);
        Assert.Equal(ToolHandlerCompletionStatus.Faulted, failed.HandlerCompletion);
        Assert.DoesNotContain("secret", failed.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ToolExecutionStatus.InvalidHandlerResult, malformed.Status);
        Assert.Equal(ToolHandlerCompletionStatus.Returned, malformed.HandlerCompletion);
        Assert.Null(malformed.HandlerResult);
        Assert.Null(malformed.HandlerReportedStatus);
        Assert.True(malformed.SideEffectsMayHaveOccurred);
    }

    [Fact]
    public async Task UnrelatedCancellationExceptionIsFailureAndOwnershipRecovers()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new SequenceHandler(
            _ => throw new OperationCanceledException("unrelated"),
            invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var coordinator = CreateCoordinator(setup, handlers, new ToolApprovalCoordinator());

        var failed = await coordinator.ExecuteAsync(CreateRequest(setup));
        var recovered = await coordinator.ExecuteAsync(CreateRequest(setup));

        Assert.Equal(ToolExecutionStatus.Failed, failed.Status);
        Assert.Equal(ToolExecutionErrorKind.HandlerFailure, failed.Error!.Kind);
        Assert.Equal(ToolExecutionStatus.Succeeded, recovered.Status);
    }

    [Fact]
    public async Task CancellationAfterHandlerCompletionWinsAfterOutputValidation()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        using var cancellation = new CancellationTokenSource();
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation =>
        {
            cancellation.Cancel();
            return new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}");
        }));
        var coordinator = CreateCoordinator(setup, handlers, new ToolApprovalCoordinator());

        var result = await coordinator.ExecuteAsync(CreateRequest(setup), cancellation.Token);

        Assert.Equal(ToolExecutionStatus.Cancelled, result.Status);
        Assert.Equal(ToolExecutionErrorKind.Cancellation, result.Error!.Kind);
        Assert.True(result.HandlerInvoked);
        Assert.Null(result.HandlerResult);
        Assert.Equal(ToolInvocationStatus.Succeeded, result.HandlerReportedStatus);
        Assert.Equal(ToolHandlerCompletionStatus.Returned, result.HandlerCompletion);
        Assert.Equal(ToolExecutionStatus.Cancelled, result.AuditEvidence.FinalStatus);
        Assert.Equal(ToolExecutionErrorKind.Cancellation, result.AuditEvidence.ErrorKind);
        Assert.Null(result.AuditEvidence.CleanupErrorKind);
    }

    [Fact]
    public async Task ElapsedDeadlineOverridesSuccessfulReturnAndPreservesEvidence()
    {
        var clock = new ManualTimeProvider();
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation =>
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            return new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}");
        }));
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var coordinator = new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority, clock);

        var result = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision, deadline: TimeSpan.FromSeconds(1)));

        Assert.Equal(ToolExecutionStatus.TimedOut, result.Status);
        Assert.Equal(ToolExecutionErrorKind.Timeout, result.Error!.Kind);
        Assert.Equal(ToolHandlerCompletionStatus.Returned, result.HandlerCompletion);
        Assert.Null(result.HandlerResult);
        Assert.Equal(ToolInvocationStatus.Succeeded, result.HandlerReportedStatus);
    }

    [Fact]
    public async Task HandlerFailureAfterCallerCancellationUsesCallerOutcome()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        using var cancellation = new CancellationTokenSource();
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(_ =>
        {
            cancellation.Cancel();
            throw new InvalidOperationException("handler failed after cancellation");
        }));
        var result = await CreateCoordinator(setup, handlers, new ToolApprovalCoordinator())
            .ExecuteAsync(CreateRequest(setup), cancellation.Token);

        Assert.Equal(ToolExecutionStatus.Cancelled, result.Status);
        Assert.Equal(ToolExecutionErrorKind.Cancellation, result.Error!.Kind);
    }

    [Fact]
    public async Task OutputSchemaViolationIsNotExecutionSuccess()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly, "{\"type\":\"object\",\"required\":[\"value\"],\"properties\":{\"value\":{\"type\":\"string\"}}}");
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{\"value\":3}")));
        var result = await CreateCoordinator(setup, handlers, new ToolApprovalCoordinator())
            .ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        Assert.Equal(ToolExecutionStatus.OutputSchemaViolation, result.Status);
        Assert.True(result.HandlerInvoked);
        Assert.False(result.OutputValidation.IsValid);
    }

    [Fact]
    public async Task BusyAdmissionIsNonqueuedAndIndependentCoordinatorsDoNotShareState()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handler = new BlockingHandler();
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, handler);
        var first = CreateCoordinator(setup, handlers, new ToolApprovalCoordinator());
        var otherSetup = CreateSetup(ToolRiskClassification.ReadOnly);
        var independentHandlers = new ToolHandlerRegistry();
        independentHandlers.Bind(otherSetup.Registry, otherSetup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var second = CreateCoordinator(otherSetup, independentHandlers, new ToolApprovalCoordinator());
        var running = first.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));
        await handler.Started.Task;
        var independent = await second.ExecuteAsync(CreateRequest(otherSetup));
        handler.Release.TrySetResult(null);
        await running;

        Assert.NotEqual(ToolExecutionAdmissionReason.Busy, independent.AdmissionReason);
        Assert.Equal(ToolExecutionStatus.Succeeded, independent.Status);
    }

    [Fact]
    public async Task CurrentPolicyReplacementRejectsStaleCallerAuthorization()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var authority = new ToolAuthorizationAuthority(setup.Policy, setup.Scope);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var coordinator = new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), new ToolExecutionAuthority(authority));
        authority.Replace(new ToolPermissionPolicy(), setup.Scope);

        var result = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.StaleDecision, result.AdmissionReason);
    }

    [Fact]
    public async Task SharedAuthorityPreventsInvocationAndExecutionReplayAcrossCoordinators()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var first = new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority);
        var second = new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority);
        var executionId = Guid.NewGuid();
        var firstRequest = new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision, executionId: executionId);
        var duplicateInvocation = new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision, executionId: Guid.NewGuid());

        var firstResult = await first.ExecuteAsync(firstRequest);
        var duplicateResult = await second.ExecuteAsync(duplicateInvocation);
        var distinctInvocation = CreateInvocation(setup);
        var distinctContext = new ToolPermissionEvaluationContext(distinctInvocation, setup.Scope, setup.Policy);
        var duplicateExecution = new ToolExecutionRequest(distinctInvocation, distinctContext, new ToolPermissionEvaluator().Evaluate(setup.Registry, distinctContext), executionId: executionId);
        var duplicateExecutionResult = await second.ExecuteAsync(duplicateExecution);

        Assert.Equal(ToolExecutionStatus.Succeeded, firstResult.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected, duplicateResult.AdmissionReason);
        Assert.Equal(ToolExecutionAdmissionReason.ReplayDetected, duplicateExecutionResult.AdmissionReason);
    }

    [Fact]
    public async Task RegistrationReplacementInvalidatesOldHandlerBinding()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        setup.Registry.Remove(setup.Identity.ToolId);
        var replacement = setup.Registry.Register(new ToolDefinition
        {
            ToolId = setup.Identity.ToolId,
            DisplayName = "Replacement",
            Description = "Replacement synthetic handler",
            InputSchemaJson = "{\"type\":\"object\"}",
            Classification = ToolRiskClassification.ReadOnly
        });
        var invocation = setup.Registry.ValidateInvocation(new ToolInvocationRequest { ToolId = replacement.ToolId, InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" });
        var context = new ToolPermissionEvaluationContext(invocation, setup.Scope, new ToolPermissionPolicy([new ToolPermissionGrant(replacement, setup.Scope)]));
        var decision = new ToolPermissionEvaluator().Evaluate(setup.Registry, context);
        var coordinator = new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), new ToolExecutionAuthority(new ToolAuthorizationAuthority(context.Policy, setup.Scope)));

        var result = await coordinator.ExecuteAsync(new ToolExecutionRequest(invocation, context, decision));

        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.HandlerMissing, result.AdmissionReason);
        Assert.Throws<InvalidOperationException>(() => handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(_ => new ToolInvocationResult(Guid.NewGuid(), replacement.ToolId, ToolInvocationStatus.Succeeded, "{}"))));
    }

    [Fact]
    public void RemoveThenRebindSameIdentityIsRejectedButStaleCleanupSucceeds()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));

        Assert.True(handlers.Remove(setup.Registry, setup.Identity));
        Assert.False(handlers.Remove(setup.Registry, setup.Identity));
        Assert.Throws<InvalidOperationException>(() => handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(_ => throw new InvalidOperationException())));

        setup.Registry.Remove(setup.Identity.ToolId);
        Assert.False(handlers.Remove(setup.Registry, setup.Identity));

        var replacement = setup.Registry.Register(new ToolDefinition
        {
            ToolId = setup.Identity.ToolId,
            DisplayName = "Replacement",
            Description = "Replacement synthetic handler",
            InputSchemaJson = "{\"type\":\"object\"}",
            Classification = ToolRiskClassification.ReadOnly
        });
        handlers.Bind(setup.Registry, replacement, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
    }

    [Fact]
    public async Task ConcurrentConflictingCompositionHasOneWinnerAndNoPartialAttachment()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var first = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var second = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var barrier = new Barrier(2);

        static Task<(ToolExecutionAuthority Authority, Exception? Error)> ComposeAsync(Barrier barrier, ToolRegistry registry, ToolHandlerRegistry handlers, ToolExecutionAuthority authority) => Task.Run(() =>
        {
            barrier.SignalAndWait();
            try
            {
                _ = new ToolExecutionCoordinator(registry, handlers, new ToolApprovalCoordinator(), authority);
                return (authority, (Exception?)null);
            }
            catch (Exception exception)
            {
                return (authority, exception);
            }
        });

        var results = await Task.WhenAll(
            ComposeAsync(barrier, setup.Registry, handlers, first),
            ComposeAsync(barrier, setup.Registry, handlers, second));

        Assert.Equal(1, results.Count(result => result.Error is null));
        Assert.Equal(1, results.Count(result => result.Error is InvalidOperationException));

        var losingAuthority = results.Single(result => result.Error is InvalidOperationException).Authority;
        var fresh = CreateSetup(ToolRiskClassification.ReadOnly);
        var freshHandlers = new ToolHandlerRegistry();
        freshHandlers.Bind(fresh.Registry, fresh.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        _ = new ToolExecutionCoordinator(fresh.Registry, freshHandlers, new ToolApprovalCoordinator(), losingAuthority);
    }

    [Fact]
    public async Task ConcurrentHandlerMutationDuringCompositionRemainsConsistent()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var second = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var barrier = new Barrier(2);

        var compose = Task.Run(() =>
        {
            barrier.SignalAndWait();
            _ = new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority);
        });
        var mutate = Task.Run(() =>
        {
            barrier.SignalAndWait();
            handlers.Bind(second.Registry, second.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        });

        await Task.WhenAll(compose, mutate);
        Assert.True(handlers.IsBound(setup.Registry, setup.Identity));
        Assert.True(handlers.IsBound(second.Registry, second.Identity));
    }

    [Fact]
    public async Task OldApprovalCannotAuthorizeReplacementRegistration()
    {
        var setup = CreateSetup(ToolRiskClassification.Modification);
        var handlers = new ToolHandlerRegistry();
        var oldHandler = new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}"));
        handlers.Bind(setup.Registry, setup.Identity, oldHandler);
        var approvals = new ToolApprovalCoordinator();
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        _ = new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority);
        var pending = approvals.CreatePending(setup.Registry, setup.Context, setup.Decision, "modify", TimeSpan.FromMinutes(1));
        _ = approvals.Approve(pending.RequestId, setup.Registry, setup.Context);

        Assert.True(handlers.Remove(setup.Registry, setup.Identity));
        Assert.True(setup.Registry.Remove(setup.Identity.ToolId));
        var replacement = setup.Registry.Register(new ToolDefinition
        {
            ToolId = setup.Identity.ToolId,
            DisplayName = "Replacement",
            Description = "Replacement synthetic handler",
            InputSchemaJson = "{\"type\":\"object\"}",
            Classification = ToolRiskClassification.Modification
        });
        var replacementHandler = new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}"));
        handlers.Bind(setup.Registry, replacement, replacementHandler);
        var invocation = setup.Registry.ValidateInvocation(new ToolInvocationRequest { ToolId = replacement.ToolId, InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" });
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(replacement, setup.Scope)]);
        authority.Authorization.Replace(policy, setup.Scope);
        var context = new ToolPermissionEvaluationContext(invocation, setup.Scope, policy);
        var decision = new ToolPermissionEvaluator().Evaluate(setup.Registry, context);

        var result = await new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority)
            .ExecuteAsync(new ToolExecutionRequest(invocation, context, decision, pending.RequestId));

        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ApprovalUnavailable, result.AdmissionReason);
        Assert.Equal(0, replacementHandler.Count);
        Assert.Equal(0, oldHandler.Count);
    }

    [Fact]
    public void StaleHandlerCleanupSucceedsAfterRegistrationRemoval()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));

        Assert.True(setup.Registry.Remove(setup.Identity.ToolId));
        Assert.True(handlers.Remove(setup.Registry, setup.Identity));
        Assert.False(handlers.IsBound(setup.Registry, setup.Identity));
    }

    [Fact]
    public async Task ApprovalConsumptionAndCompositionUseCompatibleLockOrdering()
    {
        var setup = CreateSetup(ToolRiskClassification.Modification);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var approvals = new ToolApprovalCoordinator();
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var initial = new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority);
        var pending = approvals.CreatePending(setup.Registry, setup.Context, setup.Decision, "modify", TimeSpan.FromMinutes(1));
        var approved = approvals.Approve(pending.RequestId, setup.Registry, setup.Context);
        var barrier = new Barrier(2);

        var execute = Task.Run(async () =>
        {
            barrier.SignalAndWait();
            return await initial.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, approved.PermissionDecision, pending.RequestId));
        });
        var compose = Task.Run(() =>
        {
            barrier.SignalAndWait();
            return new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority);
        });

        var execution = await execute;
        var composed = await compose;
        Assert.Equal(ToolExecutionStatus.Succeeded, execution.Status);
        Assert.NotNull(composed);
    }

    [Fact]
    public void HandlerRegistryCompositionRejectsIdentityOwnedByAnotherRegistry()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var firstHandlers = new ToolHandlerRegistry();
        firstHandlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        _ = new ToolExecutionCoordinator(setup.Registry, firstHandlers, new ToolApprovalCoordinator(), authority);

        var secondHandlers = new ToolHandlerRegistry();
        secondHandlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));

        Assert.Throws<InvalidOperationException>(() => new ToolExecutionCoordinator(setup.Registry, secondHandlers, new ToolApprovalCoordinator(), authority));
    }

    [Fact]
    public void FailedCompositionDoesNotAttachPartially()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var firstAuthority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var firstHandlers = new ToolHandlerRegistry();
        firstHandlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        _ = new ToolExecutionCoordinator(setup.Registry, firstHandlers, new ToolApprovalCoordinator(), firstAuthority);

        var secondHandlers = new ToolHandlerRegistry();
        secondHandlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        Assert.Throws<InvalidOperationException>(() => new ToolExecutionCoordinator(setup.Registry, secondHandlers, new ToolApprovalCoordinator(), firstAuthority));

        var isolatedSetup = CreateSetup(ToolRiskClassification.ReadOnly);
        secondHandlers.Bind(isolatedSetup.Registry, isolatedSetup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var isolatedAuthority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(isolatedSetup.Policy, isolatedSetup.Scope));
        var isolatedCoordinator = new ToolExecutionCoordinator(isolatedSetup.Registry, secondHandlers, new ToolApprovalCoordinator(), isolatedAuthority);
        Assert.NotNull(isolatedCoordinator);
    }

    [Theory]
    [InlineData(ToolRiskClassification.Analysis)]
    [InlineData(ToolRiskClassification.Proposal)]
    public async Task AnalysisAndProposalClassificationsExecuteWithCurrentGrant(ToolRiskClassification classification)
    {
        var setup = CreateSetup(classification);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var result = await new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority)
            .ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));

        Assert.Equal(ToolExecutionStatus.Succeeded, result.Status);
    }

    [Fact]
    public async Task DeadlineProducesConsistentTimeoutEvidence()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handler = new CancellationAwareHandler();
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, handler);
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));
        var request = new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision, deadline: TimeSpan.FromMilliseconds(20));

        var result = await new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), authority).ExecuteAsync(request);

        Assert.Equal(ToolExecutionStatus.TimedOut, result.Status);
        Assert.Equal(ToolExecutionErrorKind.Timeout, result.Error!.Kind);
        Assert.True(result.HandlerInvoked);
        Assert.True(handler.Completed);
        Assert.Equal(ToolHandlerCompletionStatus.Returned, result.HandlerCompletion);
    }

    [Fact]
    public void ExecutionCoordinatorRequiresTrustedAuthority()
    {
        var setup = CreateSetup(ToolRiskClassification.ReadOnly);
        var handlers = new ToolHandlerRegistry();

        Assert.Throws<ArgumentNullException>(() => new ToolExecutionCoordinator(setup.Registry, handlers, new ToolApprovalCoordinator(), null!));
    }

    [Fact]
    public async Task FailedAdmissionDoesNotConsumeReplayCapacity()
    {
        var setup = CreateSetup(ToolRiskClassification.Modification);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope), replayCapacity: 1);
        var approvals = new ToolApprovalCoordinator();
        var coordinator = new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority);
        var withoutApproval = await coordinator.ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, setup.Decision));
        var pending = approvals.CreatePending(setup.Registry, setup.Context, setup.Decision, "modify", TimeSpan.FromMinutes(1));
        var approved = approvals.Approve(pending.RequestId, setup.Registry, setup.Context);
        var request = new ToolExecutionRequest(setup.Invocation, setup.Context, approved.PermissionDecision, pending.RequestId);

        var executed = await new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority).ExecuteAsync(request);

        Assert.Equal(ToolExecutionAdmissionReason.ApprovalRequired, withoutApproval.AdmissionReason);
        Assert.Equal(ToolExecutionStatus.Succeeded, executed.Status);
    }

    [Fact]
    public async Task ExpiredApprovalCannotExecute()
    {
        var clock = new ManualTimeProvider();
        var setup = CreateSetup(ToolRiskClassification.Modification);
        var handlers = new ToolHandlerRegistry();
        handlers.Bind(setup.Registry, setup.Identity, new ResultHandler(invocation => new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}")));
        var approvals = new ToolApprovalCoordinator(clock);
        var pending = approvals.CreatePending(setup.Registry, setup.Context, setup.Decision, "modify", TimeSpan.FromMinutes(1));
        var approved = approvals.Approve(pending.RequestId, setup.Registry, setup.Context);
        clock.Advance(TimeSpan.FromMinutes(1));
        var authority = new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope));

        var result = await new ToolExecutionCoordinator(setup.Registry, handlers, approvals, authority)
            .ExecuteAsync(new ToolExecutionRequest(setup.Invocation, setup.Context, approved.PermissionDecision, pending.RequestId));

        Assert.Equal(ToolExecutionStatus.Rejected, result.Status);
        Assert.Equal(ToolExecutionAdmissionReason.ApprovalExpired, result.AdmissionReason);
    }

    private static Setup CreateSetup(ToolRiskClassification classification, string? outputSchema = null)
    {
        var registry = new ToolRegistry();
        var definition = new ToolDefinition
        {
            ToolId = "synthetic.execute",
            DisplayName = "Synthetic execution",
            Description = "Deterministic execution test handler",
            InputSchemaJson = "{\"type\":\"object\"}",
            OutputSchemaJson = outputSchema,
            Classification = classification
        };
        var identity = registry.Register(definition);
        var invocation = registry.ValidateInvocation(new ToolInvocationRequest { ToolId = identity.ToolId, InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" });
        var scope = new ToolScopeIdentity("test-scope");
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var context = new ToolPermissionEvaluationContext(invocation, scope, policy);
        var decision = new ToolPermissionEvaluator().Evaluate(registry, context);
        return new Setup(registry, identity, invocation, scope, policy, context, decision);
    }

    private static ValidatedToolInvocation CreateInvocation(Setup setup) => setup.Registry.ValidateInvocation(new ToolInvocationRequest
    {
        ToolId = setup.Identity.ToolId,
        InvocationId = Guid.NewGuid(),
        ArgumentsJson = "{}"
    });

    private static ToolExecutionRequest CreateRequest(Setup setup)
    {
        var invocation = CreateInvocation(setup);
        var context = new ToolPermissionEvaluationContext(invocation, setup.Scope, setup.Policy);
        return new ToolExecutionRequest(invocation, context, new ToolPermissionEvaluator().Evaluate(setup.Registry, context));
    }

    private static ToolExecutionCoordinator CreateCoordinator(Setup setup, ToolHandlerRegistry handlers, ToolApprovalCoordinator approvals) =>
        new(setup.Registry, handlers, approvals, new ToolExecutionAuthority(new ToolAuthorizationAuthority(setup.Policy, setup.Scope)));

    private sealed record Setup(ToolRegistry Registry, ToolRegistrationIdentity Identity, ValidatedToolInvocation Invocation, ToolScopeIdentity Scope, ToolPermissionPolicy Policy, ToolPermissionEvaluationContext Context, ToolPermissionDecision Decision);

    private sealed class ResultHandler(Func<ValidatedToolInvocation, ToolInvocationResult> resultFactory) : IToolHandler
    {
        public int Count { get; private set; }
        public Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.FromResult(resultFactory(invocation));
        }
    }

    private sealed class SequenceHandler(params Func<ValidatedToolInvocation, ToolInvocationResult>[] results) : IToolHandler
    {
        private int _index;

        public Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            var index = Math.Min(Interlocked.Increment(ref _index) - 1, results.Length - 1);
            return Task.FromResult(results[index](invocation));
        }
    }

    private sealed class BlockingHandler : IToolHandler
    {
        public TaskCompletionSource<object?> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<object?> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(null);
            await Release.Task.ConfigureAwait(false);
            return new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}");
        }
    }

    private sealed class CancellationAwareHandler : IToolHandler
    {
        public bool Completed { get; private set; }

        public async Task<ToolInvocationResult> InvokeAsync(ValidatedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            Completed = true;
            return new ToolInvocationResult(invocation.Request.InvocationId, invocation.Request.ToolId, ToolInvocationStatus.Succeeded, "{}");
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _timestamp;
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan duration)
        {
            _timestamp += duration.Ticks;
            _now += duration;
        }
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
