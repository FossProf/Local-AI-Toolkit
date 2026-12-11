using System.Text.Json;

namespace LocalAI.Core.Models;

public sealed record StructuredChatRequest
{
    public required ChatRequest Chat { get; init; }
    public required JsonElement Schema { get; init; }
}
