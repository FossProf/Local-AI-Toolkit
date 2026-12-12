using System.Text.Json;
using LocalAI.Core.Headless;

namespace LocalAI.Core.Tools;

public sealed class ToolRegistry
{
    private sealed record Entry(ToolDefinition Definition, ToolRegistrationIdentity Identity);

    private readonly object _gate = new();
    private readonly Guid _registryId = Guid.NewGuid();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private ToolAdmissionGate? _admissionGate;

    public Guid RegistryId => _registryId;

    public ToolRegistrationIdentity Register(ToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ValidateDefinition(definition);
        var snapshot = definition with { };
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            if (_entries.ContainsKey(snapshot.ToolId))
            {
                throw new InvalidOperationException($"Tool '{snapshot.ToolId}' is already registered.");
            }

            var identity = new ToolRegistrationIdentity(_registryId, Guid.NewGuid(), snapshot.ToolId);
            _entries.Add(snapshot.ToolId, new Entry(snapshot, identity));
            return identity;
        }
    }

    public bool Remove(string toolId)
    {
        ToolIdentifier.Validate(toolId, nameof(toolId));
        lock (ToolAdmissionGate.CompositionSyncRoot)
        lock (_admissionGate?.SyncRoot ?? _gate)
        lock (_gate)
        {
            return _entries.Remove(toolId);
        }
    }

    public ToolDefinition? Get(string toolId)
    {
        ToolIdentifier.Validate(toolId, nameof(toolId));
        lock (_gate)
        {
            return _entries.TryGetValue(toolId, out var entry) ? entry.Definition with { } : null;
        }
    }

    public ToolRegistrationSnapshot? GetRegistration(string toolId)
    {
        ToolIdentifier.Validate(toolId, nameof(toolId));
        lock (_gate)
        {
            return _entries.TryGetValue(toolId, out var entry)
                ? new ToolRegistrationSnapshot { Definition = entry.Definition with { }, Identity = entry.Identity }
                : null;
        }
    }

    public IReadOnlyList<ToolDefinition> List()
    {
        lock (_gate)
        {
            var snapshots = _entries.Values.Select(entry => entry.Definition with { }).OrderBy(definition => definition.ToolId, StringComparer.Ordinal).ToArray();
            return Array.AsReadOnly(snapshots);
        }
    }

    public bool IsCurrent(ValidatedToolInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        lock (_gate)
        {
            return invocation.Registration.RegistryId == _registryId
                && _entries.TryGetValue(invocation.Registration.ToolId, out var entry)
                && entry.Identity == invocation.Registration;
        }
    }

    public bool IsCurrent(ToolRegistrationIdentity registration)
    {
        lock (_gate)
        {
            return registration.RegistryId == _registryId
                && _entries.TryGetValue(registration.ToolId, out var entry)
                && entry.Identity == registration;
        }
    }

    internal void AttachAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("A tool registry cannot belong to multiple execution admission authorities.");
            _admissionGate = gate;
        }
    }

    internal void ValidateAdmissionGate(ToolAdmissionGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        lock (_gate)
        {
            if (_admissionGate is not null && !ReferenceEquals(_admissionGate, gate))
                throw new InvalidOperationException("A tool registry cannot belong to multiple execution admission authorities.");
        }
    }

    public ValidatedToolInvocation ValidateInvocation(ToolInvocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ToolIdentifier.Validate(request.ToolId, nameof(request.ToolId));
        if (request.InvocationId == Guid.Empty)
        {
            throw new ArgumentException("InvocationId must not be empty.", nameof(request));
        }
        if (string.IsNullOrWhiteSpace(request.ArgumentsJson))
        {
            throw new ArgumentException("ArgumentsJson must contain a JSON value.", nameof(request));
        }
        if (request.ArgumentsJson.Length > ToolContractLimits.MaxArgumentJsonCharacters)
        {
            throw new ArgumentException("ArgumentsJson exceeds the configured character limit.", nameof(request));
        }

        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(request.ToolId, out entry!))
            {
                throw new KeyNotFoundException($"Tool '{request.ToolId}' is not registered.");
            }
        }

        JsonDocument arguments;
        try { arguments = JsonDocument.Parse(request.ArgumentsJson); }
        catch (JsonException ex) { throw new ArgumentException("ArgumentsJson must contain valid JSON.", nameof(request), ex); }
        using (arguments)
        {
            var diagnostics = StructuredSchemaValidator.ValidateInstance(entry.Definition.InputSchemaJson, arguments.RootElement.GetRawText());
            if (diagnostics.Count > 0)
            {
                throw new ArgumentException($"Invocation arguments do not satisfy tool '{request.ToolId}' input schema: {string.Join("; ", diagnostics)}", nameof(request));
            }

            return ValidatedToolInvocation.Create(request with { }, entry.Definition with { }, arguments.RootElement.Clone(), entry.Identity);
        }
    }

    private static void ValidateDefinition(ToolDefinition definition)
    {
        ToolIdentifier.Validate(definition.ToolId, nameof(definition));
        if (string.IsNullOrWhiteSpace(definition.DisplayName) || definition.DisplayName.Length > ToolContractLimits.MaxDisplayNameLength)
        {
            throw new ArgumentException($"DisplayName must be 1-{ToolContractLimits.MaxDisplayNameLength} characters.", nameof(definition));
        }
        if (string.IsNullOrWhiteSpace(definition.Description) || definition.Description.Length > ToolContractLimits.MaxDescriptionLength)
        {
            throw new ArgumentException($"Description must be 1-{ToolContractLimits.MaxDescriptionLength} characters.", nameof(definition));
        }
        if (!Enum.IsDefined(definition.Classification))
        {
            throw new ArgumentException("Classification is not supported.", nameof(definition));
        }
        StructuredSchemaValidator.ValidateDefinition(definition.InputSchemaJson);
        if (definition.OutputSchemaJson is not null)
        {
            StructuredSchemaValidator.ValidateDefinition(definition.OutputSchemaJson);
        }
    }
}
