namespace LocalAI.Core.Models;

public sealed record ChatRequestOptions
{
    public static readonly ChatRequestOptions Default = new();

    public double? Temperature { get; init; } = 0.1;
    public int? ContextWindow { get; init; } = 4096;
    public int? MaxOutputTokens { get; init; }
    public TimeSpan? KeepAlive { get; init; } = TimeSpan.FromMinutes(15);
}
