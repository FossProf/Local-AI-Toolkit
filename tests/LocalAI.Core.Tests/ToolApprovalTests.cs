using LocalAI.Core.Tools;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ToolApprovalTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    [Fact]
    public void CurrentApprovalRequiredDecisionCreatesPendingRequest()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();

        var snapshot = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "Apply the approved synthetic change", TimeSpan.FromMinutes(5));

        Assert.Equal(ToolApprovalStatus.Pending, snapshot.Status);
        Assert.Equal(setup.Invocation.ArgumentsFingerprint, snapshot.Invocation.ArgumentsFingerprint);
        Assert.Equal(setup.Decision.PolicyId, snapshot.PolicyId);
        Assert.Single(coordinator.ListPending());
    }

    [Fact]
    public void AllowedAndDeniedDecisionsCannotCreateApprovalRequests()
    {
        var allowed = CreateSetup(ToolRiskClassification.ReadOnly);
        var denied = CreateSetup(ToolRiskClassification.Destructive);
        var coordinator = new ToolApprovalCoordinator();

        Assert.Throws<InvalidOperationException>(() => coordinator.CreatePending(allowed.Registry, allowed.Context, allowed.Decision, "preview", TimeSpan.FromMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => coordinator.CreatePending(denied.Registry, denied.Context, denied.Decision, "preview", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void ApproveRechecksPermissionAndResolvesExactlyOnce()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));

        var approved = coordinator.Approve(pending.RequestId, setup.Registry, setup.Context);

        Assert.Equal(ToolApprovalStatus.Approved, approved.Status);
        Assert.Equal(ToolApprovalResolutionReason.ApprovedByHost, approved.Resolution!.Reason);
        Assert.Throws<InvalidOperationException>(() => coordinator.Reject(pending.RequestId));
    }

    [Fact]
    public void RejectCancelAndInvalidateAreTerminal()
    {
        var coordinator = new ToolApprovalCoordinator();
        foreach (var action in new Func<Guid, ToolApprovalRequestSnapshot>[]
        {
            coordinator.Reject,
            coordinator.Cancel,
            coordinator.Invalidate
        })
        {
            var setup = CreateSetup();
            var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
            var resolved = action(pending.RequestId);
            Assert.NotEqual(ToolApprovalStatus.Pending, resolved.Status);
            Assert.Throws<InvalidOperationException>(() => coordinator.Approve(pending.RequestId, setup.Registry, setup.Context));
        }
    }

    [Fact]
    public void DeterministicClockExpiresPendingRequestWithoutBackgroundTimer()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));

        clock.Advance(TimeSpan.FromMinutes(1));
        var expired = coordinator.Get(pending.RequestId);

        Assert.Equal(ToolApprovalStatus.Expired, expired!.Status);
        Assert.Equal(ToolApprovalResolutionReason.ExpiredByClock, expired.Resolution!.Reason);
        Assert.Empty(coordinator.ListPending());
    }

    [Fact]
    public void ApprovedRequestIsNotEligibleAfterExactExpirationBoundary()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Approve(pending.RequestId, setup.Registry, setup.Context);

        clock.Advance(TimeSpan.FromMinutes(1));
        var admission = coordinator.CheckAdmission(pending.RequestId, setup.Registry, setup.Context);

        Assert.False(admission.IsEligible);
        Assert.Equal(ToolApprovalAdmissionReason.ApprovalExpired, admission.Reason);
        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(pending.RequestId)!.Status);
        Assert.Equal(ToolApprovalResolutionReason.ApprovedByHost, coordinator.Get(pending.RequestId)!.Resolution!.Reason);
    }

    [Fact]
    public void ExpiredApprovedRequestCanBeCleanedExplicitly()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var approved = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Approve(approved.RequestId, setup.Registry, setup.Context);
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, coordinator.RemoveTerminalRequests());
        Assert.Null(coordinator.Get(approved.RequestId));
    }

    [Fact]
    public void AdmissionChecksDeadlineImmediatelyBeforeReturningEligible()
    {
        var clock = new BoundaryTimeProvider(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1), boundaryCall: 5);
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var approved = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Approve(approved.RequestId, setup.Registry, setup.Context);

        var admission = coordinator.CheckAdmission(approved.RequestId, setup.Registry, setup.Context);

        Assert.False(admission.IsEligible);
        Assert.Equal(ToolApprovalAdmissionReason.ApprovalExpired, admission.Reason);
        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(approved.RequestId)!.Status);
    }

    [Fact]
    public void ExplicitExpirationBeforeDeadlineIsNotClockExpiration()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));

        Assert.Throws<InvalidOperationException>(() => coordinator.Expire(pending.RequestId));
        Assert.Equal(ToolApprovalStatus.Pending, coordinator.Get(pending.RequestId)!.Status);
    }

    [Fact]
    public void ApprovalAtDeadlinePublishesExpiredInsteadOfApproved()
    {
        var clock = new BoundaryTimeProvider(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(1), boundaryCall: 3);
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));

        var resolved = coordinator.Approve(pending.RequestId, setup.Registry, setup.Context);

        Assert.Equal(ToolApprovalStatus.Expired, resolved.Status);
        Assert.Equal(ToolApprovalResolutionReason.ExpiredByClock, resolved.Resolution!.Reason);
        Assert.Equal(resolved.ExpiresAt, resolved.Resolution.ResolvedAt);
        Assert.Empty(coordinator.ListPending());
        Assert.False(coordinator.TryConsume(pending.RequestId, setup.Registry, setup.Context).IsConsumed);
    }

    [Fact]
    public void BackwardClockCannotReviveApprovalsObservedDuringUnrelatedAdmission()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var setup = CreateSetup();
        var pendingSetup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var approved = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "approved", TimeSpan.FromMinutes(1));
        coordinator.Approve(approved.RequestId, setup.Registry, setup.Context);
        var pending = coordinator.CreatePending(pendingSetup.Registry, pendingSetup.Context, pendingSetup.Decision, "pending", TimeSpan.FromMinutes(1));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(ToolApprovalAdmissionReason.UnknownRequest, coordinator.CheckAdmission(Guid.NewGuid(), setup.Registry, setup.Context).Reason);
        clock.Advance(TimeSpan.FromMinutes(-1));

        Assert.Equal(ToolApprovalAdmissionReason.ApprovalExpired, coordinator.CheckAdmission(approved.RequestId, setup.Registry, setup.Context).Reason);
        Assert.Equal(ToolApprovalConsumptionReason.ApprovalExpired, coordinator.TryConsume(approved.RequestId, setup.Registry, setup.Context).Reason);
        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(approved.RequestId)!.Status);
        Assert.Equal(ToolApprovalStatus.Expired, coordinator.Get(pending.RequestId)!.Status);
        Assert.Equal(pending.ExpiresAt, coordinator.Get(pending.RequestId)!.Resolution!.ResolvedAt);
    }

    [Fact]
    public async Task ConcurrentApprovedConsumptionHasExactlyOneWinner()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator(clock);
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Approve(pending.RequestId, setup.Registry, setup.Context);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const int contenders = 8;
        var readyCount = 0;
        var attempts = Enumerable.Range(0, contenders).Select(_ => Task.Run(async () =>
        {
            if (Interlocked.Increment(ref readyCount) == contenders)
            {
                ready.SetResult();
            }
            await start.Task.WaitAsync(WaitLimit);
            return coordinator.TryConsume(pending.RequestId, setup.Registry, setup.Context);
        })).ToArray();
        try
        {
            await ready.Task.WaitAsync(WaitLimit);
        }
        finally
        {
            start.TrySetResult();
        }

        var results = await Task.WhenAll(attempts).WaitAsync(WaitLimit);
        Assert.Single(results, result => result.IsConsumed && result.Reason == ToolApprovalConsumptionReason.Consumed);
        Assert.Equal(contenders - 1, results.Count(result => result.Reason == ToolApprovalConsumptionReason.ApprovalConsumed));
        Assert.True(coordinator.Get(pending.RequestId)!.IsConsumed);
    }

    [Fact]
    public void TerminalCleanupRemovesOnlyTerminalRecordsAndRemovedAdmissionFails()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        var terminalSetup = CreateSetup();
        var terminal = coordinator.CreatePending(terminalSetup.Registry, terminalSetup.Context, terminalSetup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Reject(terminal.RequestId);

        Assert.Equal(1, coordinator.RemoveTerminalRequests());
        Assert.Null(coordinator.Get(terminal.RequestId));
        Assert.Equal(ToolApprovalStatus.Pending, coordinator.Get(pending.RequestId)!.Status);
        Assert.Equal(ToolApprovalAdmissionReason.UnknownRequest, coordinator.CheckAdmission(terminal.RequestId, terminalSetup.Registry, terminalSetup.Context).Reason);
    }

    [Fact]
    public void CreationBelowCapacityRetainsTerminalAndValidApprovalRecords()
    {
        var coordinator = new ToolApprovalCoordinator();
        var approvedSetup = CreateSetup();
        var approved = coordinator.CreatePending(approvedSetup.Registry, approvedSetup.Context, approvedSetup.Decision, "approved", TimeSpan.FromMinutes(1));
        coordinator.Approve(approved.RequestId, approvedSetup.Registry, approvedSetup.Context);
        var terminalSetup = CreateSetup();
        var terminal = coordinator.CreatePending(terminalSetup.Registry, terminalSetup.Context, terminalSetup.Decision, "terminal", TimeSpan.FromMinutes(1));
        coordinator.Reject(terminal.RequestId);
        var newSetup = CreateSetup();
        coordinator.CreatePending(newSetup.Registry, newSetup.Context, newSetup.Decision, "new", TimeSpan.FromMinutes(1));

        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(approved.RequestId)!.Status);
        Assert.Equal(ToolApprovalStatus.Rejected, coordinator.Get(terminal.RequestId)!.Status);
    }

    [Fact]
    public void DuplicateActiveApprovalIsRejected()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));

        Assert.Throws<InvalidOperationException>(() => coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "same invocation", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void UnexpiredApprovedRequestIsAnActiveDuplicate()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var approved = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Approve(approved.RequestId, setup.Registry, setup.Context);

        Assert.Throws<InvalidOperationException>(() => coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "duplicate", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void TerminalRetentionIsBoundedWithoutEvictingPendingRequests()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var coordinator = new ToolApprovalCoordinator(clock);
        var pendingSetup = CreateSetup();
        var pending = coordinator.CreatePending(pendingSetup.Registry, pendingSetup.Context, pendingSetup.Decision, "pending", TimeSpan.FromMinutes(1));
        var approvedSetup = CreateSetup();
        var approved = coordinator.CreatePending(approvedSetup.Registry, approvedSetup.Context, approvedSetup.Decision, "approved", TimeSpan.FromMinutes(1));
        coordinator.Approve(approved.RequestId, approvedSetup.Registry, approvedSetup.Context);
        var terminalIds = new List<Guid>();

        for (var index = 0; index < ToolApprovalLimits.MaxRetainedRequests - 2; index++)
        {
            var setup = CreateSetup();
            var created = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "terminal", TimeSpan.FromMinutes(1));
            coordinator.Reject(created.RequestId);
            terminalIds.Add(created.RequestId);
            clock.Advance(TimeSpan.FromTicks(1));
        }

        Assert.All(terminalIds, id => Assert.Equal(ToolApprovalStatus.Rejected, coordinator.Get(id)!.Status));
        var replacementSetup = CreateSetup();
        var replacement = coordinator.CreatePending(replacementSetup.Registry, replacementSetup.Context, replacementSetup.Decision, "replacement", TimeSpan.FromMinutes(1));

        Assert.Equal(ToolApprovalStatus.Pending, coordinator.Get(pending.RequestId)!.Status);
        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(approved.RequestId)!.Status);
        Assert.Null(coordinator.Get(terminalIds[0]));
        Assert.All(terminalIds.Skip(1), id => Assert.Equal(ToolApprovalStatus.Rejected, coordinator.Get(id)!.Status));
        Assert.Equal(ToolApprovalStatus.Pending, coordinator.Get(replacement.RequestId)!.Status);
    }

    [Fact]
    public void FullActiveRetentionRejectsCreationUntilAnApprovalExpires()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var coordinator = new ToolApprovalCoordinator(clock);
        Guid first = default;
        for (var index = 0; index < ToolApprovalLimits.MaxRetainedRequests; index++)
        {
            var setup = CreateSetup();
            var lifetime = index == 0 ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(2);
            var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "active", lifetime);
            coordinator.Approve(pending.RequestId, setup.Registry, setup.Context);
            if (index == 0)
            {
                first = pending.RequestId;
            }
        }

        var extra = CreateSetup();
        Assert.Throws<InvalidOperationException>(() => coordinator.CreatePending(extra.Registry, extra.Context, extra.Decision, "extra", TimeSpan.FromMinutes(1)));
        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(first)!.Status);
        clock.Advance(TimeSpan.FromMinutes(1));
        var created = coordinator.CreatePending(extra.Registry, extra.Context, extra.Decision, "extra", TimeSpan.FromMinutes(1));
        Assert.Null(coordinator.Get(first));
        Assert.Equal(ToolApprovalStatus.Pending, created.Status);
    }

    [Fact]
    public async Task ConcurrentDuplicateCreationHasOneWinner()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var results = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            try
            {
                coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        })).ToArray();

        await Task.WhenAll(results);
        Assert.Single(results, task => task.Result);
        Assert.Single(coordinator.ListPending());
    }

    [Fact]
    public void ChangedArgumentsInvalidateApproval()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        var changed = setup.Registry.ValidateInvocation(new ToolInvocationRequest { ToolId = setup.Invocation.Request.ToolId, InvocationId = setup.Invocation.Request.InvocationId, ArgumentsJson = "{\"changed\":true}" });
        var context = new ToolPermissionEvaluationContext(changed, setup.Scope, setup.Policy);

        var invalidated = coordinator.Approve(pending.RequestId, setup.Registry, context);

        Assert.Equal(ToolApprovalStatus.Invalidated, invalidated.Status);
        Assert.Equal(ToolApprovalResolutionReason.InvalidatedByInvocationMismatch, invalidated.Resolution!.Reason);
    }

    [Fact]
    public void ChangedRegistrationPolicyAndScopeInvalidateApproval()
    {
        var registrationSetup = CreateSetup();
        var registrationCoordinator = new ToolApprovalCoordinator();
        var registrationPending = registrationCoordinator.CreatePending(registrationSetup.Registry, registrationSetup.Context, registrationSetup.Decision, "preview", TimeSpan.FromMinutes(1));
        registrationSetup.Registry.Remove(registrationSetup.Identity.ToolId);
        registrationSetup.Registry.Register(Definition(registrationSetup.Identity.ToolId, ToolRiskClassification.Modification));
        Assert.Equal(ToolApprovalResolutionReason.InvalidatedByRegistrationChange, registrationCoordinator.Approve(registrationPending.RequestId, registrationSetup.Registry, registrationSetup.Context).Resolution!.Reason);

        var policySetup = CreateSetup();
        var policyCoordinator = new ToolApprovalCoordinator();
        var policyPending = policyCoordinator.CreatePending(policySetup.Registry, policySetup.Context, policySetup.Decision, "preview", TimeSpan.FromMinutes(1));
        var replacementPolicy = new ToolPermissionPolicy([new ToolPermissionGrant(policySetup.Identity, policySetup.Scope)]);
        var replacementContext = new ToolPermissionEvaluationContext(policySetup.Invocation, policySetup.Scope, replacementPolicy);
        Assert.Equal(ToolApprovalResolutionReason.InvalidatedByPolicyChange, policyCoordinator.Approve(policyPending.RequestId, policySetup.Registry, replacementContext).Resolution!.Reason);

        var scopeSetup = CreateSetup();
        var scopeCoordinator = new ToolApprovalCoordinator();
        var scopePending = scopeCoordinator.CreatePending(scopeSetup.Registry, scopeSetup.Context, scopeSetup.Decision, "preview", TimeSpan.FromMinutes(1));
        var changedScopeContext = new ToolPermissionEvaluationContext(scopeSetup.Invocation, new ToolScopeIdentity("other-scope"), scopeSetup.Policy);
        Assert.Equal(ToolApprovalResolutionReason.InvalidatedByScopeChange, scopeCoordinator.Approve(scopePending.RequestId, scopeSetup.Registry, changedScopeContext).Resolution!.Reason);
    }

    [Fact]
    public void AdmissionEligibilityRechecksApprovedRequestWithoutExecution()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        coordinator.Approve(pending.RequestId, setup.Registry, setup.Context);

        var eligible = coordinator.CheckAdmission(pending.RequestId, setup.Registry, setup.Context);
        var replacement = new ToolPermissionPolicy([new ToolPermissionGrant(setup.Identity, setup.Scope)]);
        var stale = coordinator.CheckAdmission(pending.RequestId, setup.Registry, new ToolPermissionEvaluationContext(setup.Invocation, setup.Scope, replacement));

        Assert.True(eligible.IsEligible);
        Assert.Equal(ToolApprovalAdmissionReason.Eligible, eligible.Reason);
        Assert.False(stale.IsEligible);
        Assert.Equal(ToolApprovalAdmissionReason.PolicyMismatch, stale.Reason);
    }

    [Fact]
    public async Task ConcurrentResolutionHasOneWinner()
    {
        var setup = CreateSetup();
        var coordinator = new ToolApprovalCoordinator();
        var pending = coordinator.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));
        var results = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            try { return coordinator.Approve(pending.RequestId, setup.Registry, setup.Context).Status; }
            catch (InvalidOperationException) { return ToolApprovalStatus.Pending; }
        })).ToArray();

        await Task.WhenAll(results);
        Assert.Single(results, task => task.Result == ToolApprovalStatus.Approved);
        Assert.Equal(ToolApprovalStatus.Approved, coordinator.Get(pending.RequestId)!.Status);
    }

    [Fact]
    public void SnapshotsAreImmutableAndCoordinatorsAreIndependent()
    {
        var setup = CreateSetup();
        var first = new ToolApprovalCoordinator();
        var second = new ToolApprovalCoordinator();
        var pending = first.CreatePending(setup.Registry, setup.Context, setup.Decision, "preview", TimeSpan.FromMinutes(1));

        Assert.NotNull(first.Get(pending.RequestId));
        Assert.Null(second.Get(pending.RequestId));
        Assert.Throws<ArgumentException>(() => first.CreatePending(setup.Registry, setup.Context, setup.Decision, new string('x', ToolApprovalLimits.MaxPreviewCharacters + 1), TimeSpan.FromMinutes(1)));
    }

    private static Setup CreateSetup(ToolRiskClassification classification = ToolRiskClassification.Modification)
    {
        var registry = new ToolRegistry();
        var identity = registry.Register(Definition($"inspect.approval.{classification.ToString().ToLowerInvariant()}", classification));
        var invocation = registry.ValidateInvocation(new ToolInvocationRequest { ToolId = identity.ToolId, InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" });
        var scope = new ToolScopeIdentity("project-a");
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var context = new ToolPermissionEvaluationContext(invocation, scope, policy);
        var decision = new ToolPermissionEvaluator().Evaluate(registry, context);
        return new Setup(registry, identity, invocation, scope, policy, context, decision);
    }

    private static ToolDefinition Definition(string toolId, ToolRiskClassification classification) => new()
    {
        ToolId = toolId,
        DisplayName = "Synthetic tool",
        Description = "Synthetic approval tool",
        InputSchemaJson = "{\"type\":\"object\"}",
        Classification = classification
    };

    private sealed record Setup(ToolRegistry Registry, ToolRegistrationIdentity Identity, ValidatedToolInvocation Invocation, ToolScopeIdentity Scope, ToolPermissionPolicy Policy, ToolPermissionEvaluationContext Context, ToolPermissionDecision Decision);

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;
        public ManualTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class BoundaryTimeProvider(DateTimeOffset initial, DateTimeOffset boundary, int boundaryCall) : TimeProvider
    {
        private int _calls;
        public override DateTimeOffset GetUtcNow() => Interlocked.Increment(ref _calls) >= boundaryCall ? boundary : initial;
    }
}
