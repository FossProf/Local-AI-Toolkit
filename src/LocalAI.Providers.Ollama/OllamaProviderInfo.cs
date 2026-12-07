namespace LocalAI.Providers.Ollama;

/// <summary>
/// Placeholder for the Ollama provider implementation (S1+).
/// </summary>
public static class OllamaProviderInfo
{
    public const string ProviderName = "Ollama";

    /// <summary>
    /// Confirms the provider is wired against the Core toolkit identity.
    /// </summary>
    public static string ToolkitProduct => Core.ToolkitInfo.ProductName;
}
