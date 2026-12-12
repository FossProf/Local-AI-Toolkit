using LocalAI.Core.Tools;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ToolRegistryTests
{
    private const string InputSchema = "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\"}},\"required\":[\"value\"],\"additionalProperties\":false}";

    [Fact]
    public void ValidRegistrationIsDiscoverableAsMetadataOnly()
    {
        var registry = new ToolRegistry();
        registry.Register(Definition("inspect.read", ToolRiskClassification.ReadOnly));

        var discovered = Assert.Single(registry.List());
        Assert.Equal("inspect.read", discovered.ToolId);
        Assert.Equal(ToolRiskClassification.ReadOnly, discovered.Classification);
        Assert.Null(discovered.GetType().GetProperty("Handler"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Inspect.Read")]
    [InlineData("1inspect")]
    [InlineData("inspect tool")]
    [InlineData("inspect/")]
    public void InvalidIdentifiersAreRejected(string toolId)
    {
        var registry = new ToolRegistry();
        Assert.Throws<ArgumentException>(() => registry.Register(Definition(toolId, ToolRiskClassification.Analysis)));
    }

    [Fact]
    public void IdentifierBoundariesRejectTrailingControlsAndOversizeValues()
    {
        var registry = new ToolRegistry();
        registry.Register(Definition("a", ToolRiskClassification.ReadOnly));
        registry.Register(Definition(new string('b', ToolContractLimits.MaxToolIdLength), ToolRiskClassification.ReadOnly));

        Assert.Throws<ArgumentException>(() => registry.Register(Definition("inspect\n", ToolRiskClassification.ReadOnly)));
        Assert.Throws<ArgumentException>(() => registry.Register(Definition(new string('c', ToolContractLimits.MaxToolIdLength + 1), ToolRiskClassification.ReadOnly)));
    }

    [Fact]
    public void InvalidDefinitionSchemasAreRejectedBeforeRegistration()
    {
        var registry = new ToolRegistry();
        Assert.Throws<ArgumentException>(() => registry.Register(Definition("inspect.invalid", ToolRiskClassification.Analysis) with { InputSchemaJson = "{\"$ref\":\"https://example.invalid/schema\"}" }));
        Assert.Throws<ArgumentException>(() => registry.Register(Definition("inspect.invalid-classification", (ToolRiskClassification)999)));
        Assert.Empty(registry.List());
    }

    [Fact]
    public void DuplicateIdentifiersAreRejectedAndRemovalIsExplicit()
    {
        var registry = new ToolRegistry();
        registry.Register(Definition("inspect.duplicate", ToolRiskClassification.Proposal));
        Assert.Throws<InvalidOperationException>(() => registry.Register(Definition("inspect.duplicate", ToolRiskClassification.Modification)));
        Assert.True(registry.Remove("inspect.duplicate"));
        Assert.False(registry.Remove("inspect.duplicate"));
        Assert.Null(registry.Get("inspect.duplicate"));
    }

    [Fact]
    public void RegistriesAreIndependent()
    {
        var first = new ToolRegistry();
        var second = new ToolRegistry();
        first.Register(Definition("inspect.one", ToolRiskClassification.ReadOnly));

        Assert.NotNull(first.Get("inspect.one"));
        Assert.Null(second.Get("inspect.one"));
    }

    [Fact]
    public void ValidatedInvocationCannotBeConstructedOrReusedAcrossRegistries()
    {
        var first = new ToolRegistry();
        var second = new ToolRegistry();
        var firstRegistration = first.Register(Definition("inspect.identity", ToolRiskClassification.Analysis));
        second.Register(Definition("inspect.identity", ToolRiskClassification.Analysis));
        var request = new ToolInvocationRequest { ToolId = "inspect.identity", InvocationId = Guid.NewGuid(), ArgumentsJson = "{\"value\":\"alpha\"}" };
        var validated = first.ValidateInvocation(request);

        Assert.Equal(firstRegistration, validated.Registration);
        Assert.True(first.IsCurrent(validated));
        Assert.False(second.IsCurrent(validated));
        Assert.Empty(typeof(ValidatedToolInvocation).GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
    }

    [Fact]
    public void RemovalAndReregistrationInvalidatePreviousRegistrationIdentity()
    {
        var registry = new ToolRegistry();
        var firstIdentity = registry.Register(Definition("inspect.revision", ToolRiskClassification.Analysis));
        var validated = registry.ValidateInvocation(new ToolInvocationRequest { ToolId = "inspect.revision", InvocationId = Guid.NewGuid(), ArgumentsJson = "{\"value\":\"alpha\"}" });

        Assert.True(registry.Remove("inspect.revision"));
        var secondIdentity = registry.Register(Definition("inspect.revision", ToolRiskClassification.Analysis));

        Assert.NotEqual(firstIdentity, secondIdentity);
        Assert.False(registry.IsCurrent(validated));
    }

    [Fact]
    public void OversizedArgumentsAndMetadataAreRejected()
    {
        var registry = new ToolRegistry();
        Assert.Throws<ArgumentException>(() => registry.Register(Definition("inspect.long-name", ToolRiskClassification.Analysis) with { DisplayName = new string('x', ToolContractLimits.MaxDisplayNameLength + 1) }));
        Assert.Throws<ArgumentException>(() => registry.Register(Definition("inspect.long-description", ToolRiskClassification.Analysis) with { Description = new string('x', ToolContractLimits.MaxDescriptionLength + 1) }));
        registry.Register(Definition("inspect.arguments", ToolRiskClassification.Analysis));

        Assert.Throws<ArgumentException>(() => registry.ValidateInvocation(new ToolInvocationRequest
        {
            ToolId = "inspect.arguments",
            InvocationId = Guid.NewGuid(),
            ArgumentsJson = new string('x', ToolContractLimits.MaxArgumentJsonCharacters + 1)
        }));
    }

    [Fact]
    public void RegistrationAndDiscoveryReturnImmutableSnapshots()
    {
        var registry = new ToolRegistry();
        var original = Definition("inspect.snapshot", ToolRiskClassification.Analysis);
        registry.Register(original);
        original = original with { Description = "changed outside registry" };

        var first = registry.Get("inspect.snapshot");
        Assert.NotNull(first);
        Assert.Equal("Synthetic tool", first!.Description);
        Assert.NotSame(first, registry.Get("inspect.snapshot"));
    }

    [Fact]
    public async Task ConcurrentRegistrationAndLookupRemainConsistent()
    {
        var registry = new ToolRegistry();
        var registrations = Enumerable.Range(0, 32).Select(index => Task.Run(() => registry.Register(Definition($"inspect.{index:D2}", ToolRiskClassification.ReadOnly))));
        await Task.WhenAll(registrations);

        Assert.Equal(32, registry.List().Count);
        Assert.All(Enumerable.Range(0, 32), index => Assert.NotNull(registry.Get($"inspect.{index:D2}")));
    }

    [Fact]
    public void InvocationArgumentsAreValidatedAgainstTheRegisteredSchema()
    {
        var registry = new ToolRegistry();
        registry.Register(Definition("inspect.validate", ToolRiskClassification.Analysis));
        var request = new ToolInvocationRequest { ToolId = "inspect.validate", InvocationId = Guid.NewGuid(), ArgumentsJson = "{\"value\":\"alpha\"}" };

        var validated = registry.ValidateInvocation(request);

        Assert.Equal(request.InvocationId, validated.Request.InvocationId);
        Assert.Equal("alpha", validated.Arguments.GetProperty("value").GetString());
    }

    [Fact]
    public void InvalidInvocationContractsAreRejectedWithoutHandlerAccess()
    {
        var registry = new ToolRegistry();
        registry.Register(Definition("inspect.validate", ToolRiskClassification.Analysis));
        Assert.Throws<ArgumentException>(() => registry.ValidateInvocation(new ToolInvocationRequest { ToolId = "inspect.validate", InvocationId = Guid.Empty, ArgumentsJson = "{}" }));
        Assert.Throws<ArgumentException>(() => registry.ValidateInvocation(new ToolInvocationRequest { ToolId = "inspect.validate", InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" }));
        Assert.Throws<KeyNotFoundException>(() => registry.ValidateInvocation(new ToolInvocationRequest { ToolId = "inspect.missing", InvocationId = Guid.NewGuid(), ArgumentsJson = "{}" }));
    }

    [Fact]
    public async Task InvocationResultPreservesCorrelationAndTypedErrorStatus()
    {
        var invocationId = Guid.NewGuid();
        var request = new ToolInvocationRequest { ToolId = "inspect.validate", InvocationId = invocationId, ArgumentsJson = "{}" };
        var result = await Task.FromResult(new ToolInvocationResult(invocationId, "inspect.validate", ToolInvocationStatus.Failed, error: new ToolInvocationError(ToolErrorCode.Failed, "Synthetic failure", ["diagnostic"])));

        Assert.Equal(invocationId, result.InvocationId);
        Assert.Equal(ToolInvocationStatus.Failed, result.Status);
        Assert.Equal(ToolErrorCode.Failed, result.Error!.Code);
        result.ValidateCorrelation(request);
        Assert.Single(result.Error.Diagnostics);
        Assert.Throws<ArgumentException>(() => result.ValidateCorrelation(request with { InvocationId = Guid.NewGuid() }));
        Assert.Throws<ArgumentException>(() => new ToolInvocationResult(invocationId, "inspect.validate", ToolInvocationStatus.Succeeded, error: result.Error));
        Assert.Throws<ArgumentException>(() => new ToolInvocationResult(invocationId, "inspect.validate", ToolInvocationStatus.Cancelled));
    }

    private static ToolDefinition Definition(string toolId, ToolRiskClassification classification) => new()
    {
        ToolId = toolId,
        DisplayName = "Synthetic tool",
        Description = "Synthetic tool",
        InputSchemaJson = InputSchema,
        OutputSchemaJson = "{\"type\":\"object\"}",
        Classification = classification
    };
}
