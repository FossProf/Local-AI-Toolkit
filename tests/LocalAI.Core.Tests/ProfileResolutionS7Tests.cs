using LocalAI.Core.Models;
using LocalAI.Core.Profiles;
using Xunit;

namespace LocalAI.Core.Tests;

public sealed class ProfileResolutionS7Tests
{
    [Fact]
    public void BlankModelOverrideAndProfile_FallBackToHostDefault()
    {
        var profile = Profile("   ");
        var resolved = AiProfileResolver.Resolve(profile, new ProfileResolutionOverrides { Model = "  " }, Defaults("host-model"));
        Assert.Equal("host-model", resolved.Model);
    }

    [Fact]
    public void BlankProfileModel_UsesNormalizedOverride()
    {
        var resolved = AiProfileResolver.Resolve(Profile("profile-model"), new ProfileResolutionOverrides { Model = "  override-model  " }, Defaults("host-model"));
        Assert.Equal("override-model", resolved.Model);
    }

    [Fact]
    public void NullHostOptions_AreRejectedExplicitly()
    {
        var ex = Assert.Throws<ArgumentException>(() => AiProfileResolver.Resolve(Profile(null), defaults: new ProfileResolutionDefaults { Model = "host", Options = null }));
        Assert.Contains("options", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static AiProfile Profile(string? model, string? profileModel = null) => new()
    {
        Id = Guid.NewGuid(), Name = "Test", Model = profileModel ?? model,
        CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, Revision = 1,
        Options = new ChatRequestOptions()
    };

    private static ProfileResolutionDefaults Defaults(string model) => new()
    {
        Model = model,
        Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) }
    };
}
