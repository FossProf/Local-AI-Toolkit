namespace LocalAI.Benchmarks.Model;

public sealed record BenchmarkFixtureManifest
{
    public required string SchemaVersion { get; init; }
    public required string Suite { get; init; }
    public string? Description { get; init; }
    public required IReadOnlyList<BenchmarkCase> Cases { get; init; }
}

public sealed record BenchmarkCase
{
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Description { get; init; }
    public string Prompt { get; init; } = string.Empty;
    public IReadOnlyList<string>? SystemMessages { get; init; }
    public BenchmarkExpectations Expectations { get; init; } = new();
    public int? MaxOutputTokens { get; init; }
    public bool RequiresManualReview { get; init; }
    public bool Unsupported { get; init; }
    public string? UnsupportedReason { get; init; }
    public string? Notes { get; init; }
}

public sealed record BenchmarkExpectations
{
    public string? ExactMatch { get; init; }
    public string? NormalizedExactMatch { get; init; }
    public IReadOnlyList<string>? RequiredContains { get; init; }
    public IReadOnlyList<string>? ForbiddenContains { get; init; }
    public IReadOnlyList<string>? RequiredRegex { get; init; }
    public IReadOnlyList<string>? ForbiddenRegex { get; init; }
    public string? ExpectedClassification { get; init; }
    public IReadOnlyList<string>? AllowedClassifications { get; init; }
    public JsonExpectation? Json { get; init; }
    public bool? ExpectCompleted { get; init; }
    public bool? ExpectLengthLimited { get; init; }
}

public sealed record JsonExpectation
{
    public bool MustBeValidJson { get; init; } = true;
    public IReadOnlyList<string>? RequiredProperties { get; init; }
    public Dictionary<string, string>? ExpectedStringValues { get; init; }
}
