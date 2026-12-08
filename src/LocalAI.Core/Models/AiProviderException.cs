namespace LocalAI.Core.Models;

public sealed class AiProviderException : Exception
{
    public AiProviderException(string message) : base(message)
    {
        Category = AiProviderErrorCategory.ProviderRejected;
    }

    public AiProviderException(string message, Exception innerException) : base(message, innerException)
    {
        Category = AiProviderErrorCategory.ProviderRejected;
    }

    public AiProviderException(AiProviderErrorCategory category, string message, bool isTransient = false, int? httpStatusCode = null, string? providerDetail = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Category = category;
        IsTransient = isTransient;
        HttpStatusCode = httpStatusCode;
        ProviderDetail = providerDetail;
    }

    public AiProviderErrorCategory Category { get; }
    public bool IsTransient { get; }
    public int? HttpStatusCode { get; }
    public string? ProviderDetail { get; }
}
