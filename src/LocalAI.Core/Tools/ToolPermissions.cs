namespace LocalAI.Core.Tools;

public readonly record struct ToolScopeIdentity
{
    public ToolScopeIdentity(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Scope identity is required.", nameof(value));
        Value = value;
    }

    public string Value { get; }
}

public sealed class ToolPermissionGrant
{
    public ToolPermissionGrant(ToolRegistrationIdentity registration, ToolScopeIdentity scope)
    {
        if (registration == default || string.IsNullOrWhiteSpace(registration.ToolId)) throw new ArgumentException("A valid registration identity is required.", nameof(registration));
        Registration = registration;
        Scope = scope;
    }

    public ToolRegistrationIdentity Registration { get; }
    public ToolScopeIdentity Scope { get; }
}

public sealed class ToolPermissionDenial
{
    public ToolPermissionDenial(ToolRegistrationIdentity registration, ToolScopeIdentity scope)
    {
        if (registration == default || string.IsNullOrWhiteSpace(registration.ToolId)) throw new ArgumentException("A valid registration identity is required.", nameof(registration));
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
        Grants = Array.AsReadOnly((grants ?? []).Select(CloneGrant).ToArray());
        Denials = Array.AsReadOnly((denials ?? []).Select(CloneDenial).ToArray());
    }

    public IReadOnlyList<ToolPermissionGrant> Grants { get; }
    public IReadOnlyList<ToolPermissionDenial> Denials { get; }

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
    ScopeNotAuthorized
}

public sealed class ToolPermissionDecision
{
    internal ToolPermissionDecision(ValidatedToolInvocation invocation, ToolScopeIdentity scope, ToolPermissionDecisionOutcome outcome, ToolPermissionDecisionReason reason)
    {
        InvocationId = invocation.Request.InvocationId;
        ToolId = invocation.Request.ToolId;
        Registration = invocation.Registration;
        Scope = scope;
        Outcome = outcome;
        Reason = reason;
    }

    public Guid InvocationId { get; }
    public string ToolId { get; }
    public ToolRegistrationIdentity Registration { get; }
    public ToolScopeIdentity Scope { get; }
    public ToolPermissionDecisionOutcome Outcome { get; }
    public ToolPermissionDecisionReason Reason { get; }
}

public sealed class ToolPermissionEvaluator
{
    public ToolPermissionDecision Evaluate(ToolRegistry registry, ToolPermissionEvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);

        var invocation = context.Invocation;
        if (invocation.Registration.RegistryId != registry.RegistryId)
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.CrossRegistryInvocation);
        }
        if (!registry.IsCurrent(invocation))
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.StaleRegistration);
        }
        if (context.Policy is null || context.Scope == default)
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.InvalidInput);
        }

        var identity = invocation.Registration;
        if (context.Policy.Denials.Any(denial => denial.Registration == identity && denial.Scope == context.Scope))
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.ExplicitlyDenied);
        }
        if (identity.ToolId != invocation.Definition.ToolId)
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.InvalidInput);
        }
        if (invocation.Definition.Classification is ToolRiskClassification.Destructive or ToolRiskClassification.SystemExecution)
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.ClassificationDenied);
        }
        if (!context.Policy.Grants.Any(grant => grant.Registration == identity))
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.DefaultDeny);
        }
        if (!context.Policy.Grants.Any(grant => grant.Registration == identity && grant.Scope == context.Scope))
        {
            return Deny(invocation, context.Scope, ToolPermissionDecisionReason.ScopeNotAuthorized);
        }
        if (invocation.Definition.Classification == ToolRiskClassification.Modification)
        {
            return new ToolPermissionDecision(invocation, context.Scope, ToolPermissionDecisionOutcome.ApprovalRequired, ToolPermissionDecisionReason.ModificationRequiresApproval);
        }

        return new ToolPermissionDecision(invocation, context.Scope, ToolPermissionDecisionOutcome.Allowed, ToolPermissionDecisionReason.AllowedByGrant);
    }

    private static ToolPermissionDecision Deny(ValidatedToolInvocation invocation, ToolScopeIdentity scope, ToolPermissionDecisionReason reason) =>
        new(invocation, scope, ToolPermissionDecisionOutcome.Denied, reason);
}
