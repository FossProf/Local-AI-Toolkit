namespace LocalAI.Core.Context;

public enum HostContextScope
{
    Conversation,
    Request
}

public sealed record HostContextItem
{
    public required Guid Id { get; init; }
    public required string Source { get; init; }
    public required string Content { get; init; }
    public HostContextScope Scope { get; init; } = HostContextScope.Conversation;
    public int Order { get; init; }
}

public sealed record ContextBudget
{
    public const int DefaultMaxCharacters = 8192;
    public int MaxCharacters { get; init; } = DefaultMaxCharacters;

    public void Validate()
    {
        if (MaxCharacters <= 0) throw new ArgumentOutOfRangeException(nameof(MaxCharacters), "Context budget must be positive.");
    }
}

public sealed record HostContextSnapshot
{
    public static HostContextSnapshot Empty { get; } = new([], new ContextBudget());

    public HostContextSnapshot(IReadOnlyList<HostContextItem> items, ContextBudget budget)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(budget);
        budget.Validate();
        var ordered = items.OrderBy(item => item.Order).ThenBy(item => item.Source, StringComparer.Ordinal).ThenBy(item => item.Id).ToArray();
        ValidateItems(ordered, budget);
        Items = Array.AsReadOnly(ordered);
        Budget = budget;
    }

    public IReadOnlyList<HostContextItem> Items { get; }
    public ContextBudget Budget { get; }

    public HostContextSnapshot Without(Guid id) => new(Items.Where(item => item.Id != id).ToArray(), Budget);

    internal static void ValidateItems(IEnumerable<HostContextItem> items, ContextBudget budget)
    {
        var seen = new HashSet<Guid>();
        var total = 0;
        foreach (var item in items)
        {
            if (item.Id == Guid.Empty) throw new ArgumentException("Context identity must be non-empty.", nameof(items));
            if (string.IsNullOrWhiteSpace(item.Source)) throw new ArgumentException("Context source is required.", nameof(items));
            if (string.IsNullOrWhiteSpace(item.Content)) throw new ArgumentException("Context content is required.", nameof(items));
            if (!seen.Add(item.Id)) throw new ArgumentException($"Context identity '{item.Id}' is duplicated.", nameof(items));
            checked { total += item.Source.Length + item.Content.Length; }
        }

        if (total > budget.MaxCharacters)
        {
            throw new InvalidOperationException($"Host context exceeds the configured {budget.MaxCharacters}-character budget; no context was omitted.");
        }
    }
}
