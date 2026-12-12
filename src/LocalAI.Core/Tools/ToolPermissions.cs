namespace LocalAI.Core.Tools;

public readonly record struct ToolScopeIdentity
{
    public ToolScopeIdentity(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > ToolContractLimits.MaxScopeIdentityLength)
            throw new ArgumentException($"Scope identity must be 1-{ToolContractLimits.MaxScopeIdentityLength} characters.", nameof(value));
        Value = value;
    }

    public string Value { get; }
}

public sealed class ToolPermissionGrant
{
    public ToolPermissionGrant(ToolRegistrationIdentity registration, ToolScopeIdentity scope)
    {
        ValidateRegistration(registration, nameof(registration));
        if (scope == default) throw new ArgumentException("A valid scope identity is required.", nameof(scope));
        Registration = registration;
        Scope = scope;
    }

    public ToolRegistrationIdentity Registration { get; }
    public ToolScopeIdentity Scope { get; }

    private static void ValidateRegistration(ToolRegistrationIdentity registration, string parameterName)
    {
        if (registration.RegistryId == Guid.Empty || registration.RegistrationId == Guid.Empty)
            throw new ArgumentException("A valid registration identity is required.", parameterName);
        ToolIdentifier.Validate(registration.ToolId, parameterName);
    }
}

public sealed class ToolPermissionDenial
{
    public ToolPermissionDenial(ToolRegistrationIdentity registration, ToolScopeIdentity scope)
    {
        if (registration.RegistryId == Guid.Empty || registration.RegistrationId == Guid.Empty)
            throw new ArgumentException("A valid registration identity is required.", nameof(registration));
        ToolIdentifier.Validate(registration.ToolId, nameof(registration));
        if (scope == default) throw new ArgumentException("A valid scope identity is required.", nameof(scope));
        Registration = registration;
        Scope = scope;
    }

    public ToolRegistrationIdentity Registration { get; }
    public ToolScopeIdentity Scope { get; }
}

public sealed class ToolPermissionPolicy
{
    public ToolPermissionPolicy(IEnumerable<ToolPermissionGrant>? grants = null, IEnumerable<ToolPermissionDenial>? denials = null)
    {
        PolicyId = Guid.NewGuid();
        Grants = Array.AsReadOnly((grants ?? []).Select(CloneGrant).ToArray());
        Denials = Array.AsReadOnly((denials ?? []).Select(CloneDenial).ToArray());
    }

    public IReadOnlyList<ToolPermissionGrant> Grants { get; }
    public IReadOnlyList<ToolPermissionDenial> Denials { get; }
    public Guid PolicyId { get; }

    private static ToolPermissionGrant CloneGrant(ToolPermissionGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return new ToolPermissionGrant(grant.Registration, grant.Scope);
    }

    private static ToolPermissionDenial CloneDenial(ToolPermissionDenial denial)
    {
        ArgumentNullException.ThrowIfNull(denial);
        return new ToolPermissionDenial(denial.Registration, denial.Scope);
    }
}

public sealed class ToolPermissionEvaluationContext
{
    public ToolPermissionEvaluationContext(ValidatedToolInvocation invocation, ToolScopeIdentity scope, ToolPermissionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(policy);
        Invocation = invocation;
        Scope = scope;
        Policy = policy;
    }

    public ValidatedToolInvocation Invocation { get; }
    public ToolScopeIdentity Scope { get; }
    public ToolPermissionPolicy Policy { get; }
}

public enum ToolPermissionDecisionOutcome
{
    Allowed,
    ApprovalRequired,
    Denied
}

public enum ToolPermissionDecisionReason
{
    AllowedByGrant,
    ModificationRequiresApproval,
    ExplicitlyDenied,
    DefaultDeny,
    ClassificationDenied,
    InvalidInput,
    StaleRegistration,
    CrossRegistryInvocation,
    ScopeNotAuthorized,
    UnsupportedClassification
}

public sealed class ToolPermissionDecision
{
    internal ToolPermissionDecision(ValidatedToolInvocation invocation, ToolScopeIdentity scope, ToolPermissionPolicy policy, ToolPermissionDecisionOutcome outcome, ToolPermissionDecisionReason reason)
    {
        InvocationId = invocation.Request.InvocationId;
        ToolId = invocation.Request.ToolId;
        Registration = invocation.Registration;
        ArgumentsFingerprint = invocation.ArgumentsFingerprint;
        Scope = scope;
        PolicyId = policy.PolicyId;
        Outcome = outcome;
        Reason = reason;
    }

    public Guid InvocationId { get; }
    public string ToolId { get; }
    public ToolRegistrationIdentity Registration { get; }
    public string ArgumentsFingerprint { get; }
    public ToolScopeIdentity Scope { get; }
    public Guid PolicyId { get; }
    public ToolPermissionDecisionOutcome Outcome { get; }
    public ToolPermissionDecisionReason Reason { get; }

    public bool Matches(ValidatedToolInvocation invocation, ToolPermissionPolicy policy, ToolScopeIdentity scope)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(policy);
        return InvocationId == invocation.Request.InvocationId
            && ToolId == invocation.Request.ToolId
            && Registration == invocation.Registration
            && StringComparer.Ordinal.Equals(ArgumentsFingerprint, invocation.ArgumentsFingerprint)
            && PolicyId == policy.PolicyId
            && Scope == scope;
    }
}

public sealed class ToolPermissionEvaluator
{
    public ToolPermissionDecision Evaluate(ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var invocation = context.Invocation;
        var policy = context.Policy;
        if (invocation.Registration.RegistryId != registry.RegistryId)
        {
            return Deny(invocation, context.Scope, policy, ToolPermissionDecisionReason.CrossRegistryInvocation);
        }
        if (!registry.IsCurrent(invocation))
        {
            return Deny(invocation, context.Scope, policy, ToolPermissionDecisionReason.StaleRegistration);
        }
        if (policy is null || context.Scope == default)
        {
            return Deny(invocation, context.Scope, context.Policy, ToolPermissionDecisionReason.InvalidInput);
        }

        var identity = invocation.Registration;
        if (context.Policy.Denials.Any(denial => denial.Registration == identity && denial.Scope == context.Scope))
        {
            return Deny(invocation, context.Scope, policy, ToolPermissionDecisionReason.ExplicitlyDenied);
        }
        if (identity.ToolId != invocation.Definition.ToolId)
        {
            return Deny(invocation, context.Scope, policy, ToolPermissionDecisionReason.InvalidInput);
        }
        return invocation.Definition.Classification switch
        {
            ToolRiskClassification.Destructive or ToolRiskClassification.SystemExecution => Deny(invocation, context.Scope, policy, ToolPermissionDecisionReason.ClassificationDenied),
            ToolRiskClassification.Modification => HasScopeGrant(policy, identity, context.Scope)
                ? new ToolPermissionDecision(invocation, context.Scope, policy, ToolPermissionDecisionOutcome.ApprovalRequired, ToolPermissionDecisionReason.ModificationRequiresApproval)
                : DenyForGrant(policy, invocation, context.Scope, identity),
            ToolRiskClassification.ReadOnly or ToolRiskClassification.Analysis or ToolRiskClassification.Proposal => HasScopeGrant(policy, identity, context.Scope)
                ? new ToolPermissionDecision(invocation, context.Scope, policy, ToolPermissionDecisionOutcome.Allowed, ToolPermissionDecisionReason.AllowedByGrant)
                : DenyForGrant(policy, invocation, context.Scope, identity),
            _ => Deny(invocation, context.Scope, policy, ToolPermissionDecisionReason.UnsupportedClassification)
        };
    }

    private static bool HasScopeGrant(ToolPermissionPolicy policy, ToolRegistrationIdentity identity, ToolScopeIdentity scope) =>
        policy.Grants.Any(grant => grant.Registration == identity && grant.Scope == scope);

    private static ToolPermissionDecision DenyForGrant(ToolPermissionPolicy policy, ValidatedToolInvocation invocation, ToolScopeIdentity scope, ToolRegistrationIdentity identity) =>
        !policy.Grants.Any(grant => grant.Registration == identity)
            ? Deny(invocation, scope, policy, ToolPermissionDecisionReason.DefaultDeny)
            : Deny(invocation, scope, policy, ToolPermissionDecisionReason.ScopeNotAuthorized);

    private static ToolPermissionDecision Deny(ValidatedToolInvocation invocation, ToolScopeIdentity scope, ToolPermissionPolicy policy, ToolPermissionDecisionReason reason) =>
        new(invocation, scope, policy, ToolPermissionDecisionOutcome.Denied, reason);
}
