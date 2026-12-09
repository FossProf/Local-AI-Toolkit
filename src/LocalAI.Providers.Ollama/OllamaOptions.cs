namespace LocalAI.Providers.Ollama;

public sealed record OllamaOptions
{
    public static OllamaOptions Default => new();
    public static readonly TimeSpan DefaultInferenceTimeout = TimeSpan.FromSeconds(600);
    public static readonly TimeSpan DefaultHealthTimeout = TimeSpan.FromSeconds(10);

    public Uri Endpoint { get; init; } = new("http://127.0.0.1:11434");
    public string DefaultModel { get; init; } = "qwen2.5:7b";
    public int MaxConcurrency { get; init; } = 1;
    public TimeSpan InferenceTimeout { get; init; } = DefaultInferenceTimeout;
    public TimeSpan HealthTimeout { get; init; } = DefaultHealthTimeout;
    public ChatRequestDefaults Defaults { get; init; } = new();

    public sealed record ChatRequestDefaults
    {
        public double? Temperature { get; init; } = 0.1;
        public int? ContextWindow { get; init; } = 4096;
        public int? MaxOutputTokens { get; init; } = 2048;
        public TimeSpan? KeepAlive { get; init; } = TimeSpan.FromMinutes(15);
    }
}
