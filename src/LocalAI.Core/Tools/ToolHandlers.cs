namespace LocalAI.Core.Tools;

public sealed record ToolHandlerBindingSnapshot
{
    public required ToolRegistrationIdentity Registration { get; init; }
}

public sealed class ToolHandlerRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<ToolRegistrationIdentity, IToolHandler> _handlers = new();
    private readonly HashSet<ToolRegistrationIdentity> _boundIdentities = new();
    private ToolAdmissionGate? _admissionGate;
    private ToolExecutionAuthority? _executionAuthority;

    public ToolHandlerBindingSnapshot Bind(ToolRegistry registry, ToolRegistrationIdentity registration, IToolHandler handler)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handler);
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        {
            ValidateRegistration(registry, registration);
            lock (_gate)
            {
                if (_boundIdentities.Contains(registration))
                    throw new InvalidOperationException("A registration identity can have only one handler binding for its lifetime.");
                if (_boundIdentities.Count >= ToolExecutionLimits.MaxBindingIdentities)
                    throw new InvalidOperationException("The retained handler binding identity limit has been reached.");
                if (_executionAuthority is not null && !_executionAuthority.ReserveHandlerBinding(registration, this))
                    throw new InvalidOperationException("The registration identity is already reserved by this execution authority.");
                _boundIdentities.Add(registration);
                if (_handlers.ContainsKey(registration))
                    throw new InvalidOperationException("A handler is already bound to this registration identity.");
                _handlers.Add(registration, handler);
                return new ToolHandlerBindingSnapshot { Registration = registration };
            }
        }
    }

    public bool Remove(ToolRegistry registry, ToolRegistrationIdentity registration)
    {
        ArgumentNullException.ThrowIfNull(registry);
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        {
            ValidateRegistrationIdentity(registry, registration);
            lock (_gate) return _handlers.Remove(registration);
        }
    }

    public bool IsBound(ToolRegistry registry, ToolRegistrationIdentity registration)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (registration.RegistryId != registry.RegistryId) return false;
        lock (_gate) return _handlers.ContainsKey(registration) && registry.IsCurrent(registration);
    }

    internal bool TryGetCurrent(ToolRegistry registry, ValidatedToolInvocation invocation, out IToolHandler? handler)
    {
        handler = null;
        if (invocation.Registration.RegistryId != registry.RegistryId || !registry.IsCurrent(invocation)) return false;
        lock (_gate) return _handlers.TryGetValue(invocation.Registration, out handler);
    }

    internal void AttachAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("A handler registry cannot belong to multiple execution admission authorities.");
            _admissionGate = gate;
        }
    }

    internal void ValidateAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("A handler registry cannot belong to multiple execution admission authorities.");
        }
    }

    internal void ValidateExecutionAuthority(ToolExecutionAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        lock (_gate)
        {
            if (_executionAuthority is not null && !ReferenceEquals(_executionAuthority, authority))
                throw new InvalidOperationException("A handler registry cannot belong to multiple execution authorities.");
            if (!authority.CanReserveHandlerBindings(_boundIdentities, this))
                throw new InvalidOperationException("A handler binding identity is already reserved by this execution authority or capacity is exhausted.");
        }
    }

    internal void AttachExecutionAuthority(ToolExecutionAuthority authority)
    {
        lock (_gate)
        {
            foreach (var identity in _boundIdentities)
                authority.ReserveHandlerBinding(identity, this);
            _executionAuthority = authority;
        }
    }

    private static void ValidateRegistration(ToolRegistry registry, ToolRegistrationIdentity registration)
    {
        ValidateRegistrationIdentity(registry, registration);
        if (!registry.IsCurrent(registration))
            throw new InvalidOperationException("The handler registration is stale or not registered.");
    }

    private static void ValidateRegistrationIdentity(ToolRegistry registry, ToolRegistrationIdentity registration)
    {
        if (registration.RegistryId != registry.RegistryId || registration.RegistrationId == Guid.Empty)
            throw new ArgumentException("The handler registration must belong to the supplied registry and be nonempty.", nameof(registration));
        ToolIdentifier.Validate(registration.ToolId, nameof(registration));
    }
}
