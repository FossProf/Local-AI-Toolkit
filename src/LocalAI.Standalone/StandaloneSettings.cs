using System.IO;
using System.Text.Json;
using LocalAI.Core.Models;

namespace LocalAI.Standalone;

public sealed record StandaloneSettings
{
    public string Endpoint { get; init; } = "http://127.0.0.1:11434";
    public string DefaultModel { get; init; } = "qwen2.5:7b";
    public int InferenceTimeoutSeconds { get; init; } = 600;
    public int HealthTimeoutSeconds { get; init; } = 10;
    public ChatRequestOptions Options { get; init; } = new()
    {
        Temperature = 0.1,
        ContextWindow = 4096,
        MaxOutputTokens = 2048,
        KeepAlive = TimeSpan.FromMinutes(15)
    };

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LocalAI Toolkit",
        "settings.json");

    public static StandaloneSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<StandaloneSettings>(File.ReadAllText(FilePath));
                if (settings is not null) return settings;
            }
        }
        catch (JsonException) { }
        return new StandaloneSettings();
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
