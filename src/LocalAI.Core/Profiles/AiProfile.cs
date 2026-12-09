using LocalAI.Core.Models;

namespace LocalAI.Core.Profiles;

public sealed record AiProfile
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string? SystemInstruction { get; init; }
    public string? Model { get; init; }
    public ChatRequestOptions Options { get; init; } = new();
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; init; }
    public required long Revision { get; init; }
    public bool IsDefault { get; init; }
}
