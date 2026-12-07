namespace LocalAI.Core.Models;

public sealed record ChatRequestOptions
{
    public static readonly ChatRequestOptions Default = new()
    {
        Temperature = 0.1,
        ContextWindow = 4096,
        KeepAlive = TimeSpan.FromMinutes(15)
    };

    public double? Temperature { get; init; }
    public int? ContextWindow { get; init; }
    public int? MaxOutputTokens { get; init; }
    public TimeSpan? KeepAlive { get; init; }
}
