namespace LocalAI.Core.Tools;

public sealed record ToolHandlerBindingSnapshot
{
    public required ToolRegistrationIdentity Registration { get; init; }
}

public sealed class ToolHandlerRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<ToolRegistrationIdentity, IToolHandler> _handlers = new();
    private ToolAdmissionGate? _admissionGate;

    public ToolHandlerBindingSnapshot Bind(ToolRegistry registry, ToolRegistrationIdentity registration, IToolHandler handler)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handler);
        lock (_admissionGate?.SyncRoot ?? _gate)
        {
            ValidateRegistration(registry, registration);
            lock (_gate)
            {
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
