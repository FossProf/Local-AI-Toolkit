using LocalAI.Core.Models;

namespace LocalAI.Core.Profiles;

public static class AiProfileDefaults
{
    public static readonly Guid GenericAssistantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public static CreateAiProfileRequest GenericAssistantRequest => new()
    {
        Name = "Generic Assistant",
        Description = "A general-purpose local assistant profile.",
        SystemInstruction = "You are a helpful, concise assistant.",
        Options = new ChatRequestOptions(),
        IsDefault = true
    };
}
