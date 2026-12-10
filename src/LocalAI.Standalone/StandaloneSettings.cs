using System.IO;
using System.Text.Json;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;
using LocalAI.Providers.Ollama;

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

    public static StandaloneSettings Load(string? path = null)
    {
        path ??= FilePath;
        if (!File.Exists(path)) return new StandaloneSettings();

        try
        {
            var settings = JsonSerializer.Deserialize<StandaloneSettings>(File.ReadAllText(path))
                ?? throw new InvalidDataException("The settings file is empty.");
            settings.Validate();
            return settings;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The settings file is not valid JSON: {exception.Message}", exception);
        }
    }

    public void Validate()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint)) throw new ArgumentException("Endpoint must be an absolute URI.", nameof(Endpoint));
        if (Options is null) throw new ArgumentException("Inference options are required.", nameof(Options));
        if (Options.Temperature is null || Options.ContextWindow is null || Options.MaxOutputTokens is null || Options.KeepAlive is null)
            throw new ArgumentException("Standalone settings require complete inference defaults.", nameof(Options));
        AiProfileResolver.Validate(Options);
        if (InferenceTimeoutSeconds <= 0 || HealthTimeoutSeconds <= 0) throw new ArgumentException("Timeouts must be positive.");
        try
        {
            OllamaChatProvider.Validate(new OllamaOptions
            {
                Endpoint = endpoint,
                DefaultModel = DefaultModel,
                InferenceTimeout = TimeSpan.FromSeconds(InferenceTimeoutSeconds),
                HealthTimeout = TimeSpan.FromSeconds(HealthTimeoutSeconds),
                Defaults = new OllamaOptions.ChatRequestDefaults
                {
                    Temperature = Options.Temperature,
                    ContextWindow = Options.ContextWindow,
                    MaxOutputTokens = Options.MaxOutputTokens,
                    KeepAlive = Options.KeepAlive
                }
            });
        }
        catch (AiProviderException exception)
        {
            throw new ArgumentException(exception.Message, nameof(Endpoint), exception);
        }
    }

    public void Save(string? path = null)
    {
        path ??= FilePath;
        Validate();
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
