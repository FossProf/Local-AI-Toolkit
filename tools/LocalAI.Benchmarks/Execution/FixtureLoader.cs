using System.Text.Json;
using LocalAI.Benchmarks.Model;

namespace LocalAI.Benchmarks.Execution;

public sealed class FixtureLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public BenchmarkFixtureManifest Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Fixture path is required.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("Benchmark fixture file not found.", path);

        var json = File.ReadAllText(path);
        BenchmarkFixtureManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BenchmarkFixtureManifest>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Fixture '{path}' is not valid JSON: {ex.Message}", ex);
        }

        Validate(manifest, path);
        return manifest!;
    }

    public static void Validate(BenchmarkFixtureManifest? manifest, string sourceName = "fixture")
    {
        if (manifest is null)
        {
            throw new InvalidDataException($"{sourceName}: fixture is empty.");
        }
        if (string.IsNullOrWhiteSpace(manifest.SchemaVersion))
        {
            throw new InvalidDataException($"{sourceName}: schemaVersion is required.");
        }
        if (string.IsNullOrWhiteSpace(manifest.Suite))
        {
            throw new InvalidDataException($"{sourceName}: suite is required.");
        }
        if (manifest.Cases is null || manifest.Cases.Count == 0)
        {
            throw new InvalidDataException($"{sourceName}: at least one case is required.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in manifest.Cases)
        {
            if (string.IsNullOrWhiteSpace(c.Id))
            {
                throw new InvalidDataException($"{sourceName}: case id is required.");
            }
            if (!ids.Add(c.Id))
            {
                throw new InvalidDataException($"{sourceName}: duplicate case id '{c.Id}'.");
            }
            if (string.IsNullOrWhiteSpace(c.Category))
            {
                throw new InvalidDataException($"{sourceName}: case '{c.Id}' category is required.");
            }
            if (!c.Unsupported && string.IsNullOrWhiteSpace(c.Prompt))
            {
                throw new InvalidDataException($"{sourceName}: case '{c.Id}' prompt is required.");
            }
            if (c.Unsupported && string.IsNullOrWhiteSpace(c.UnsupportedReason))
            {
                throw new InvalidDataException($"{sourceName}: case '{c.Id}' unsupportedReason is required when unsupported=true.");
            }
            if (c.MaxOutputTokens.HasValue && c.MaxOutputTokens.Value < 1)
            {
                throw new InvalidDataException($"{sourceName}: case '{c.Id}' maxOutputTokens must be >= 1.");
            }
        }
    }
}
