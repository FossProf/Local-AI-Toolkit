using LocalAI.Core.Models;

namespace LocalAI.Core.Profiles;

public sealed record CreateAiProfileRequest
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; }
    public bool IsDefault { get; init; }
}

public sealed record UpdateAiProfileRequest
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; }
    public bool IsDefault { get; init; }
}

public sealed record ProfileResolutionOverrides
{
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; }
}

public sealed record ProfileResolutionDefaults
{
    public string? Model { get; init; }
    public ChatRequestOptions? Options { get; init; } = new();
}

public sealed record AiProfileImportOptions
{
    public bool ImportAsCopy { get; init; }
    public bool AllowDefaultChange { get; init; }
}

public sealed record ResolvedAiProfile
{
    public Guid ProfileId { get; init; }
    public long ProfileRevision { get; init; }
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public required ChatRequestOptions Options { get; init; }
}
