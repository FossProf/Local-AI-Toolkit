using System.Text.Json;
using LocalAI.Standalone;
using Xunit;

namespace LocalAI.Chat.Wpf.Tests;

public sealed class StandaloneSettingsTests
{
    [Fact]
    public void Defaults_RetainApprovedLocalDevelopmentValues()
    {
        var settings = new StandaloneSettings();
        Assert.Equal("http://127.0.0.1:11434", settings.Endpoint);
        Assert.Equal("qwen2.5:7b", settings.DefaultModel);
        Assert.Equal(600, settings.InferenceTimeoutSeconds);
        Assert.Equal(10, settings.HealthTimeoutSeconds);
        Assert.Equal(0.1, settings.Options.Temperature);
        Assert.Equal(4096, settings.Options.ContextWindow);
        Assert.Equal(2048, settings.Options.MaxOutputTokens);
        Assert.Equal(TimeSpan.FromMinutes(15), settings.Options.KeepAlive);
    }

    [Fact]
    public void Settings_RoundTripAsVersionlessLocalJson()
    {
        var original = new StandaloneSettings { DefaultModel = "synthetic-test", InferenceTimeoutSeconds = 42 };
        var restored = JsonSerializer.Deserialize<StandaloneSettings>(JsonSerializer.Serialize(original));
        Assert.NotNull(restored);
        Assert.Equal(original.DefaultModel, restored!.DefaultModel);
        Assert.Equal(original.InferenceTimeoutSeconds, restored.InferenceTimeoutSeconds);
    }
}
