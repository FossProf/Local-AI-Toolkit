using System.Text.Json;
using System.Text.RegularExpressions;
using LocalAI.Core.Headless;

namespace LocalAI.Core.Tools;

public sealed class ToolRegistry
{
    private static readonly Regex ToolIdPattern = new("^[a-z][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly object _gate = new();
    private readonly Dictionary<string, ToolDefinition> _definitions = new(StringComparer.Ordinal);

    public void Register(ToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ValidateDefinition(definition);
        var snapshot = definition with { };
        lock (_gate)
        {
            if (_definitions.ContainsKey(snapshot.ToolId))
            {
                throw new InvalidOperationException($"Tool '{snapshot.ToolId}' is already registered.");
            }
            _definitions.Add(snapshot.ToolId, snapshot);
        }
    }

    public bool Remove(string toolId)
    {
        ValidateToolId(toolId);
        lock (_gate)
        {
            return _definitions.Remove(toolId);
        }
    }

    public ToolDefinition? Get(string toolId)
    {
        ValidateToolId(toolId);
        lock (_gate)
        {
            return _definitions.TryGetValue(toolId, out var definition) ? definition with { } : null;
        }
    }

    public IReadOnlyList<ToolDefinition> List()
    {
        lock (_gate)
        {
            return _definitions.Values.Select(definition => definition with { }).OrderBy(definition => definition.ToolId, StringComparer.Ordinal).ToArray();
        }
    }

    public ValidatedToolInvocation ValidateInvocation(ToolInvocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateToolId(request.ToolId);
        if (request.InvocationId == Guid.Empty)
        {
            throw new ArgumentException("InvocationId must not be empty.", nameof(request));
        }
        if (string.IsNullOrWhiteSpace(request.ArgumentsJson))
        {
            throw new ArgumentException("ArgumentsJson must contain a JSON value.", nameof(request));
        }
        var definition = Get(request.ToolId) ?? throw new KeyNotFoundException($"Tool '{request.ToolId}' is not registered.");
        JsonDocument arguments;
        try { arguments = JsonDocument.Parse(request.ArgumentsJson); }
        catch (JsonException ex) { throw new ArgumentException("ArgumentsJson must contain valid JSON.", nameof(request), ex); }
        using (arguments)
        {
            var diagnostics = StructuredSchemaValidator.ValidateInstance(definition.InputSchemaJson, arguments.RootElement.GetRawText());
            if (diagnostics.Count > 0)
            {
                throw new ArgumentException($"Invocation arguments do not satisfy tool '{request.ToolId}' input schema: {string.Join("; ", diagnostics)}", nameof(request));
            }

            return new ValidatedToolInvocation { Request = request with { }, Definition = definition, Arguments = arguments.RootElement.Clone() };
        }
    }

    private static void ValidateDefinition(ToolDefinition definition)
    {
        ValidateToolId(definition.ToolId);
        if (string.IsNullOrWhiteSpace(definition.DisplayName))
        {
            throw new ArgumentException("DisplayName is required.", nameof(definition));
        }
        if (string.IsNullOrWhiteSpace(definition.Description))
        {
            throw new ArgumentException("Description is required.", nameof(definition));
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

    private static void ValidateToolId(string toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId) || !ToolIdPattern.IsMatch(toolId))
        {
            throw new ArgumentException("ToolId must be 1-64 characters, start with lowercase ASCII a-z, and contain only lowercase ASCII letters, digits, '.', '_' or '-'.", nameof(toolId));
        }
    }
}
