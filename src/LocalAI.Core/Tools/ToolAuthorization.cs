namespace LocalAI.Core.Tools;

public sealed record ToolAuthorizationSnapshot
{
    public required Guid AuthorityId { get; init; }
    public required Guid SnapshotId { get; init; }
    public required ToolPermissionPolicy Policy { get; init; }
    public required ToolScopeIdentity Scope { get; init; }
}

/// <summary>Trusted, host-owned current authorization state.</summary>
public sealed class ToolAuthorizationAuthority
{
    private readonly object _gate = new();
    private readonly Guid _authorityId = Guid.NewGuid();
    private ToolPermissionPolicy _policy;
    private ToolScopeIdentity _scope;
    private Guid _snapshotId;
    private ToolAdmissionGate? _admissionGate;

    public ToolAuthorizationAuthority(ToolPermissionPolicy policy, ToolScopeIdentity scope)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        if (scope == default) throw new ArgumentException("A valid scope identity is required.", nameof(scope));
        _scope = scope;
        _snapshotId = Guid.NewGuid();
    }

    public Guid AuthorityId => _authorityId;

    public ToolAuthorizationSnapshot Current
    {
        get
        {
            lock (_gate) return SnapshotLocked();
        }
    }

    public ToolAuthorizationSnapshot Replace(ToolPermissionPolicy policy, ToolScopeIdentity scope)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (scope == default) throw new ArgumentException("A valid scope identity is required.", nameof(scope));
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            _policy = policy;
            _scope = scope;
            _snapshotId = Guid.NewGuid();
            return SnapshotLocked();
        }
    }

    public ToolPermissionDecision Evaluate(ToolRegistry registry, ValidatedToolInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(invocation);
        lock (_gate)
        {
            var context = new ToolPermissionEvaluationContext(invocation, _scope, _policy);
            return new ToolPermissionEvaluator().Evaluate(registry, context);
        }
    }

    internal bool Matches(ToolAuthorizationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate) return snapshot.AuthorityId == _authorityId && snapshot.SnapshotId == _snapshotId;
    }

    internal void AttachAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("An authorization authority cannot belong to multiple execution admission authorities.");
            _admissionGate = gate;
        }
    }

    internal void ValidateAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("An authorization authority cannot belong to multiple execution admission authorities.");
        }
    }

    private ToolAuthorizationSnapshot SnapshotLocked() => new()
    {
        AuthorityId = _authorityId,
        SnapshotId = _snapshotId,
        Policy = _policy,
        Scope = _scope
    };
}
