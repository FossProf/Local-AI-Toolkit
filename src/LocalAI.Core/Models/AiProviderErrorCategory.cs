using System.Text.Json.Serialization;

namespace LocalAI.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiProviderErrorCategory
{
    InvalidConfiguration,
    InvalidRequest,
    RuntimeUnavailable,
    ModelUnavailable,
    TransportFailure,
    ProviderRejected,
    MalformedResponse,
    Timeout,
    Cancelled,
    Disposed
}
