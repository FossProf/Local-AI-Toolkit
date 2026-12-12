using LocalAI.Core.Tools;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ToolPermissionTests
{
    [Fact]
    public void DefaultPolicyDeniesWithoutAnExplicitGrant()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.ReadOnly);
        var decision = Evaluate(registry, invocation, new ToolPermissionPolicy(), new ToolScopeIdentity("project-a"));

        Assert.Equal(ToolPermissionDecisionOutcome.Denied, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.DefaultDeny, decision.Reason);
        Assert.Equal(identity, decision.Registration);
    }

    [Theory]
    [InlineData(ToolRiskClassification.ReadOnly)]
    [InlineData(ToolRiskClassification.Analysis)]
    [InlineData(ToolRiskClassification.Proposal)]
    public void ExplicitGrantAllowsNonMutatingClassifications(ToolRiskClassification classification)
    {
        var (registry, invocation, identity) = CreateInvocation(classification);
        var scope = new ToolScopeIdentity("project-a");
        var decision = Evaluate(registry, invocation, new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]), scope);

        Assert.Equal(ToolPermissionDecisionOutcome.Allowed, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.AllowedByGrant, decision.Reason);
    }

    [Fact]
    public void ModificationRequiresApprovalWhenGranted()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.Modification);
        var scope = new ToolScopeIdentity("project-a");
        var decision = Evaluate(registry, invocation, new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]), scope);

        Assert.Equal(ToolPermissionDecisionOutcome.ApprovalRequired, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.ModificationRequiresApproval, decision.Reason);
    }

    [Theory]
    [InlineData(ToolRiskClassification.Destructive)]
    [InlineData(ToolRiskClassification.SystemExecution)]
    public void DestructiveAndSystemClassificationsRemainDenied(ToolRiskClassification classification)
    {
        var (registry, invocation, identity) = CreateInvocation(classification);
        var scope = new ToolScopeIdentity("project-a");
        var decision = Evaluate(registry, invocation, new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]), scope);

        Assert.Equal(ToolPermissionDecisionOutcome.Denied, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.ClassificationDenied, decision.Reason);
    }

    [Fact]
    public void ExplicitDenialTakesPrecedenceOverGrant()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.ReadOnly);
        var scope = new ToolScopeIdentity("project-a");
        var policy = new ToolPermissionPolicy(
            [new ToolPermissionGrant(identity, scope)],
            [new ToolPermissionDenial(identity, scope)]);

        var decision = Evaluate(registry, invocation, policy, scope);

        Assert.Equal(ToolPermissionDecisionOutcome.Denied, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.ExplicitlyDenied, decision.Reason);
    }

    [Fact]
    public void UnknownAndInvalidInvocationsFailClosed()
    {
        var registry = new ToolRegistry();
        Assert.Throws<KeyNotFoundException>(() => registry.ValidateInvocation(new ToolInvocationRequest { ToolId = "missing", InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" }));
        Assert.Throws<ArgumentException>(() => new ToolScopeIdentity(" "));
        Assert.Throws<ArgumentException>(() => new ToolPermissionGrant(default, new ToolScopeIdentity("scope")));
    }

    [Fact]
    public void StaleRegistrationIsDeniedAfterRemoval()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.ReadOnly);
        var scope = new ToolScopeIdentity("project-a");
        registry.Remove(identity.ToolId);

        var decision = Evaluate(registry, invocation, new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]), scope);

        Assert.Equal(ToolPermissionDecisionOutcome.Denied, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.StaleRegistration, decision.Reason);
    }

    [Fact]
    public void CrossRegistryInvocationIsDenied()
    {
        var (first, invocation, identity) = CreateInvocation(ToolRiskClassification.ReadOnly);
        var second = new ToolRegistry();
        var secondIdentity = second.Register(Definition(identity.ToolId, ToolRiskClassification.ReadOnly));
        var scope = new ToolScopeIdentity("project-a");

        var decision = Evaluate(second, invocation, new ToolPermissionPolicy([new ToolPermissionGrant(secondIdentity, scope)]), scope);

        Assert.Equal(ToolPermissionDecisionOutcome.Denied, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.CrossRegistryInvocation, decision.Reason);
        Assert.True(first.IsCurrent(invocation));
    }

    [Fact]
    public void GrantIsRestrictedToItsAuthorizedScope()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.Analysis);
        var grantedScope = new ToolScopeIdentity("project-a");
        var requestedScope = new ToolScopeIdentity("project-b");
        var decision = Evaluate(registry, invocation, new ToolPermissionPolicy([new ToolPermissionGrant(identity, grantedScope)]), requestedScope);

        Assert.Equal(ToolPermissionDecisionOutcome.Denied, decision.Outcome);
        Assert.Equal(ToolPermissionDecisionReason.ScopeNotAuthorized, decision.Reason);
    }

    [Fact]
    public void PoliciesAreIndependentAndSnapshotTheirInputs()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.ReadOnly);
        var scope = new ToolScopeIdentity("project-a");
        var grants = new List<ToolPermissionGrant> { new(identity, scope) };
        var policy = new ToolPermissionPolicy(grants);
        grants.Clear();
        var otherPolicy = new ToolPermissionPolicy();

        Assert.Single(policy.Grants);
        Assert.Empty(otherPolicy.Grants);
        Assert.Equal(ToolPermissionDecisionOutcome.Allowed, Evaluate(registry, invocation, policy, scope).Outcome);
        Assert.Equal(ToolPermissionDecisionOutcome.Denied, Evaluate(registry, invocation, otherPolicy, scope).Outcome);
    }

    [Fact]
    public void DecisionIsBoundToInvocationAndRegistration()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.Proposal);
        var scope = new ToolScopeIdentity("project-a");
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var decision = Evaluate(registry, invocation, policy, scope);

        Assert.Equal(invocation.Request.InvocationId, decision.InvocationId);
        Assert.Equal(invocation.Request.ToolId, decision.ToolId);
        Assert.Equal(invocation.Registration, decision.Registration);
        Assert.Equal(scope, decision.Scope);
        var replacementPolicy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        Assert.False(decision.Matches(invocation, replacementPolicy, scope));
        Assert.True(decision.Matches(invocation, policy, scope));
    }

    [Fact]
    public void SameInvocationGuidWithDifferentArgumentsCannotReuseDecision()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.ReadOnly);
        var scope = new ToolScopeIdentity("project-a");
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var decision = Evaluate(registry, invocation, policy, scope);
        var differentArguments = registry.ValidateInvocation(new ToolInvocationRequest
        {
            ToolId = invocation.Request.ToolId,
            InvocationId = invocation.Request.InvocationId,
            ArgumentsJson = "{\"different\":true}"
        });

        Assert.NotEqual(invocation.ArgumentsFingerprint, differentArguments.ArgumentsFingerprint);
        Assert.False(decision.Matches(differentArguments, policy, scope));
    }

    [Fact]
    public void RegistrationAndScopeIdentitiesRejectMalformedValues()
    {
        var scope = new ToolScopeIdentity("scope");
        Assert.Throws<ArgumentException>(() => new ToolPermissionGrant(new ToolRegistrationIdentity(Guid.Empty, Guid.NewGuid(), "inspect.tool"), scope));
        Assert.Throws<ArgumentException>(() => new ToolPermissionGrant(new ToolRegistrationIdentity(Guid.NewGuid(), Guid.Empty, "inspect.tool"), scope));
        Assert.Throws<ArgumentException>(() => new ToolPermissionGrant(new ToolRegistrationIdentity(Guid.NewGuid(), Guid.NewGuid(), "Inspect.Tool"), scope));
        Assert.Throws<ArgumentException>(() => new ToolPermissionDenial(new ToolRegistrationIdentity(Guid.NewGuid(), Guid.NewGuid(), "inspect.tool"), default));
        Assert.Throws<ArgumentException>(() => new ToolScopeIdentity(new string('x', ToolContractLimits.MaxScopeIdentityLength + 1)));
    }

    [Fact]
    public void PolicyReplacementChangesDecisionIdentity()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.Analysis);
        var scope = new ToolScopeIdentity("project-a");
        var firstPolicy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var secondPolicy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var firstDecision = Evaluate(registry, invocation, firstPolicy, scope);
        var secondDecision = Evaluate(registry, invocation, secondPolicy, scope);

        Assert.NotEqual(firstPolicy.PolicyId, secondPolicy.PolicyId);
        Assert.Equal(firstPolicy.PolicyId, firstDecision.PolicyId);
        Assert.Equal(secondPolicy.PolicyId, secondDecision.PolicyId);
        Assert.False(firstDecision.Matches(invocation, secondPolicy, scope));
    }

    [Fact]
    public async Task ConcurrentEvaluationIsDeterministic()
    {
        var (registry, invocation, identity) = CreateInvocation(ToolRiskClassification.Analysis);
        var scope = new ToolScopeIdentity("project-a");
        var policy = new ToolPermissionPolicy([new ToolPermissionGrant(identity, scope)]);
        var evaluator = new ToolPermissionEvaluator();

        var decisions = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => evaluator.Evaluate(registry, new ToolPermissionEvaluationContext(invocation, scope, policy)))));

        Assert.All(decisions, decision => Assert.Equal(ToolPermissionDecisionOutcome.Allowed, decision.Outcome));
    }

    private static ToolPermissionDecision Evaluate(ToolRegistry registry, ValidatedToolInvocation invocation, ToolPermissionPolicy policy, ToolScopeIdentity scope) =>
        new ToolPermissionEvaluator().Evaluate(registry, new ToolPermissionEvaluationContext(invocation, scope, policy));

    private static (ToolRegistry Registry, ValidatedToolInvocation Invocation, ToolRegistrationIdentity Identity) CreateInvocation(ToolRiskClassification classification)
    {
        var registry = new ToolRegistry();
        var identity = registry.Register(Definition($"inspect.{classification.ToString().ToLowerInvariant()}", classification));
        var invocation = registry.ValidateInvocation(new ToolInvocationRequest { ToolId = identity.ToolId, InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" });
        return (registry, invocation, identity);
    }

    private static ToolDefinition Definition(string toolId, ToolRiskClassification classification) => new()
    {
        ToolId = toolId,
        DisplayName = "Synthetic tool",
        Description = "Synthetic tool",
        InputSchemaJson = "{\"type\":\"object\"}",
        Classification = classification
    };
}
