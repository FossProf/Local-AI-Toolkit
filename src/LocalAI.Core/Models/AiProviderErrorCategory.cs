namespace LocalAI.Core.Models;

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
