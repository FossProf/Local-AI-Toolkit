using System.Text.Json.Serialization;

namespace LocalAI.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChatCompletionStatus
{
    Completed,
    LengthLimited,
    Failed
}
