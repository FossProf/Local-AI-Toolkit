using LocalAI.Core.Context;

namespace LocalAI.Core.Attachments;

public enum AttachmentExtractionStatus
{
    Extracting,
    Ready,
    UnsupportedFormat,
    Malformed,
    LimitExceeded,
    Cancelled,
    ReadFailed
}

public enum AttachmentResource
{
    Count,
    FileBytes,
    AggregateBytes,
    ExtractedCharacters,
    ExtractionTime,
    ArchiveExpansion,
    DocumentNesting,
    ReferenceContext
}

public sealed class AttachmentLimitException(AttachmentResource resource, string message) : InvalidOperationException(message)
{
    public AttachmentResource Resource { get; } = resource;
}

public sealed record AttachmentLimits
{
    public int MaxCount { get; init; } = 8;
    public int MaxFileBytes { get; init; } = 4 * 1024 * 1024;
    public int MaxAggregateBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxExtractedCharacters { get; init; } = 200_000;
    public int MaxExcerptCharacters { get; init; } = 2_000;
    public int MaxContextCharacters { get; init; } = 6_000;
    public int MaxExpandedArchiveBytes { get; init; } = 16 * 1024 * 1024;
    public int MaxDocumentDepth { get; init; } = 48;
    public TimeSpan MaxExtractionTime { get; init; } = TimeSpan.FromSeconds(10);

    internal void Validate()
    {
        Check(MaxCount, 32, nameof(MaxCount));
        Check(MaxFileBytes, 16 * 1024 * 1024, nameof(MaxFileBytes));
        Check(MaxAggregateBytes, 64 * 1024 * 1024, nameof(MaxAggregateBytes));
        Check(MaxExtractedCharacters, 1_000_000, nameof(MaxExtractedCharacters));
        Check(MaxExcerptCharacters, 1_000_000, nameof(MaxExcerptCharacters));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxExcerptCharacters, 2);
        Check(MaxContextCharacters, 32_768, nameof(MaxContextCharacters));
        Check(MaxExpandedArchiveBytes, 32 * 1024 * 1024, nameof(MaxExpandedArchiveBytes));
        Check(MaxDocumentDepth, 64, nameof(MaxDocumentDepth));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxExtractionTime, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxExtractionTime, TimeSpan.FromMinutes(1));
    }

    private static void Check(int value, int maximum, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, maximum, name);
    }
}

/// <summary>Metadata about the selected original. The reference snapshot carries no file path or file handle.</summary>
public sealed record AttachmentSource(string DisplayName, string MediaType, long? OriginalBytes);

public sealed record AttachmentDiagnostic(string Message, AttachmentResource? Resource = null);

public sealed record AttachmentSnapshot
{
    internal AttachmentSnapshot(Guid id, AttachmentSource source) { Id = id; Source = source; }
    public Guid Id { get; }
    public AttachmentSource Source { get; internal init; }
    public AttachmentExtractionStatus Status { get; internal init; }
    public string? ExtractedText { get; internal init; }
    public AttachmentDiagnostic? Diagnostic { get; internal init; }
    public int ExcerptLength { get; internal init; }
    public bool IncludeInNextRequest { get; internal init; }
}

/// <summary>One in-memory conversation's attachments. The caller grants access to each selected stream.</summary>
public sealed class AttachmentSession
{
    private readonly object _gate = new();
    private readonly List<AttachmentSnapshot> _items = [];
    private readonly TimeProvider _clock;
    private bool _extracting;

    public AttachmentSession(AttachmentLimits? limits = null, TimeProvider? timeProvider = null)
    {
        Limits = limits ?? new AttachmentLimits();
        Limits.Validate();
        _clock = timeProvider ?? TimeProvider.System;
    }

    public AttachmentLimits Limits { get; }
    public IReadOnlyList<AttachmentSnapshot> Snapshot
    {
        get
        {
            lock (_gate)
            {
                return Array.AsReadOnly(_items.ToArray());
            }
        }
    }

    public async Task<AttachmentSnapshot> AddAsync(string displayName,
        Func<CancellationToken, ValueTask<Stream>> openSelectedFile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openSelectedFile);
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 255 ||
            displayName is "." or ".." || displayName.Any(c => c is '/' or '\\' or ':' || char.IsControl(c)))
        {
            throw new ArgumentException("An attachment needs a plain file name.", nameof(displayName));
        }

        var mediaType = AttachmentExtractor.MediaTypeFor(displayName);
        AttachmentSnapshot pending;
        int available;
        lock (_gate)
        {
            EnsureIdle();
            if (_items.Count >= Limits.MaxCount)
            {
                throw new AttachmentLimitException(AttachmentResource.Count, $"This chat allows {Limits.MaxCount} attachments. Remove one to add another.");
            }
            available = Limits.MaxAggregateBytes - _items.Where(item => item.Status == AttachmentExtractionStatus.Ready)
                .Sum(item => (int)item.Source.OriginalBytes!.Value);
            pending = new AttachmentSnapshot(Guid.NewGuid(), new AttachmentSource(displayName, mediaType, null));
            _items.Add(pending);
            _extracting = true;
        }

        var result = pending with { Status = AttachmentExtractionStatus.ReadFailed, Diagnostic = new("The selected file could not be read.") };
        try
        {
            result = await Task.Run(() => AttachmentExtractor.ExtractAsync(
                pending, openSelectedFile, Limits, available, _clock, cancellationToken)).ConfigureAwait(false);
            return result;
        }
        finally
        {
            lock (_gate)
            {
                _items[^1] = result;
                _extracting = false;
            }
        }
    }

    public void Remove(Guid id)
    {
        lock (_gate)
        {
            EnsureIdle();
            _items.RemoveAll(item => item.Id == id);
        }
    }

    public void SetIncluded(Guid id, bool included)
    {
        lock (_gate)
        {
            EnsureIdle();
            var index = _items.FindIndex(item => item.Id == id && item.Status == AttachmentExtractionStatus.Ready);
            if (index < 0)
            {
                throw new InvalidOperationException("Only extracted attachments can be included.");
            }
            _items[index] = _items[index] with { IncludeInNextRequest = included };
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            EnsureIdle();
            _items.Clear();
        }
    }

    public void ClearInclusions()
    {
        lock (_gate)
        {
            EnsureIdle();
            for (var index = 0; index < _items.Count; index++)
            {
                if (_items[index].IncludeInNextRequest)
                {
                    _items[index] = _items[index] with { IncludeInNextRequest = false };
                }
            }
        }
    }

    public HostContextSnapshot CreateRequestContext()
    {
        lock (_gate)
        {
            EnsureIdle();
            var references = _items.Where(item => item.IncludeInNextRequest).Select((item, order) =>
            {
                var text = item.ExtractedText!;
                var content = item.ExcerptLength < text.Length
                    ? $"[Excerpt: first {item.ExcerptLength} of {text.Length} characters]\n{text[..item.ExcerptLength]}"
                    : text;
                return new HostContextItem
                {
                    Id = item.Id, Source = $"Attachment: {item.Source.DisplayName}", Content = content,
                    Scope = HostContextScope.Request, Order = order
                };
            }).ToArray();
            try
            {
                return new HostContextSnapshot(references, new ContextBudget { MaxCharacters = Limits.MaxContextCharacters });
            }
            catch (InvalidOperationException)
            {
                throw new AttachmentLimitException(AttachmentResource.ReferenceContext,
                    $"Selected attachment references exceed the {Limits.MaxContextCharacters}-character rendered budget. Exclude an attachment and try again.");
            }
        }
    }

    private void EnsureIdle()
    {
        if (_extracting)
        {
            throw new InvalidOperationException("Attachment extraction is already in progress.");
        }
    }
}
