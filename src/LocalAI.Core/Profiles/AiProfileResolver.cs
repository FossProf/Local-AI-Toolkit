using System.Text.Json;
using System.Text.Json.Serialization;
using LocalAI.Core.Models;

namespace LocalAI.Core.Profiles;

public static class AiProfileResolver
{
    public static ResolvedAiProfile Resolve(AiProfile profile, ProfileResolutionOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Validate(profile.Name, profile.SystemInstruction, profile.Model, profile.Options);
        overrides ??= new ProfileResolutionOverrides();
        var profileOptions = profile.Options;
        var overrideOptions = overrides.Options;

        var options = new ChatRequestOptions
        {
            Temperature = overrideOptions?.Temperature ?? profileOptions.Temperature,
            ContextWindow = overrideOptions?.ContextWindow ?? profileOptions.ContextWindow,
            MaxOutputTokens = overrideOptions?.MaxOutputTokens ?? profileOptions.MaxOutputTokens,
            KeepAlive = overrideOptions?.KeepAlive ?? profileOptions.KeepAlive
        };
        Validate(options);
        return new ResolvedAiProfile
        {
            ProfileId = profile.Id,
            ProfileRevision = profile.Revision,
            SystemInstruction = overrides.SystemInstruction ?? profile.SystemInstruction,
            Model = overrides.Model ?? profile.Model,
            Options = options
        };
    }

    public static void Validate(string name, string? systemInstruction, string? model, ChatRequestOptions? options)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
        {
            throw new ArgumentException("Profile name is required and cannot exceed 200 characters.", nameof(name));
        }

        Validate(options ?? new ChatRequestOptions());
        if (model is not null && model.Length > 200)
        {
            throw new ArgumentException("Profile model cannot exceed 200 characters.", nameof(model));
        }
        if (systemInstruction is not null && systemInstruction.Length > 100_000)
        {
            throw new ArgumentException("Profile system instruction cannot exceed 100000 characters.", nameof(systemInstruction));
        }
    }

    public static void Validate(ChatRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Temperature is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Temperature must be between 0 and 2.");
        }
        if (options.ContextWindow is <= 0 or > 2_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ContextWindow must be positive and no greater than 2000000.");
        }
        if (options.MaxOutputTokens is <= 0 or > 2_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxOutputTokens must be positive and no greater than 2000000.");
        }
        if (options.KeepAlive is { } keepAlive && keepAlive < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "KeepAlive cannot be negative.");
        }
    }
}

public static class AiProfileJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Export(IEnumerable<AiProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        return JsonSerializer.Serialize(new AiProfileExportDocument
        {
            Version = 1,
            Profiles = profiles.OrderBy(profile => profile.Id).ToArray()
        }, Options);
    }

    public static IReadOnlyList<AiProfile> Import(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("Profile import JSON is required.", nameof(json));
        }

        AiProfileExportDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<AiProfileExportDocument>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Profile import JSON is invalid.", nameof(json), ex);
        }

        if (document is null || document.Version != 1 || document.Profiles is null)
        {
            throw new ArgumentException("Profile import version is unsupported or the profile list is missing.", nameof(json));
        }

        var ids = new HashSet<Guid>();
        foreach (var profile in document.Profiles)
        {
            if (!ids.Add(profile.Id))
            {
                throw new ArgumentException("Profile import contains duplicate IDs.", nameof(json));
            }
            AiProfileResolver.Validate(profile.Name, profile.SystemInstruction, profile.Model, profile.Options);
        }

        if (document.Profiles.Count(profile => profile.IsDefault) > 1)
        {
            throw new ArgumentException("Profile import contains multiple default profiles.", nameof(json));
        }
        return document.Profiles;
    }

    private sealed record AiProfileExportDocument
    {
        public required int Version { get; init; }
        public required IReadOnlyList<AiProfile> Profiles { get; init; }
    }
}
