using System.Text.Json;
using System.IO;
using LocalAI.Standalone;
using LocalAI.Core.Models;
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

    [Fact]
    public void Settings_SaveAndLoad_UsesExplicitIsolatedPathAndValidates()
    {
        var directory = Path.Combine(Path.GetTempPath(), "localai-s81-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var original = new StandaloneSettings { DefaultModel = "synthetic-test", InferenceTimeoutSeconds = 42 };
            original.Save(path);
            var restored = StandaloneSettings.Load(path);
            Assert.Equal(original.DefaultModel, restored.DefaultModel);
            Assert.Equal(original.InferenceTimeoutSeconds, restored.InferenceTimeoutSeconds);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Settings_Load_RejectsInvalidJsonAndNonLoopbackEndpoint()
    {
        var directory = Path.Combine(Path.GetTempPath(), "localai-s81-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(path, "{ not json }");
            Assert.Throws<InvalidDataException>(() => StandaloneSettings.Load(path));
            var invalid = new StandaloneSettings { Endpoint = "https://example.invalid" };
            Assert.Throws<ArgumentException>(() => invalid.Save(path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Settings_RejectsNonFiniteTemperature(double temperature)
    {
        var settings = new StandaloneSettings { Options = new ChatRequestOptions { Temperature = temperature, ContextWindow = 4096, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) } };
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.Validate());
    }

    [Fact]
    public void Settings_RejectsUnsupportedNumericRanges()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StandaloneSettings { Options = new ChatRequestOptions { Temperature = 0.1, ContextWindow = 2_000_001, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) } }.Validate());
        Assert.Throws<ArgumentException>(() => new StandaloneSettings { Endpoint = "http://user:pass@127.0.0.1:11434" }.Validate());
    }

    [Fact]
    public void Settings_InvalidReplacementLeavesExistingFileIntact()
    {
        var directory = Path.Combine(Path.GetTempPath(), "localai-settings-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var original = new StandaloneSettings { DefaultModel = "original-model" };
            original.Save(path);
            Assert.Throws<ArgumentException>(() => new StandaloneSettings { Endpoint = "http://example.invalid" }.Save(path));
            Assert.Equal("original-model", StandaloneSettings.Load(path).DefaultModel);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
