using System.Collections.ObjectModel;
using System.IO;
using LocalAI.Core.Attachments;
using LocalAI.Core.Context;
using LocalAI.Core.Conversation;

namespace LocalAI.Chat.Wpf;

public sealed partial class ChatViewModel
{
    private readonly AttachmentSession _attachments;
    private readonly ObservableCollection<AttachmentListItem> _attachmentRows = [];
    private ChatConversation? _attachmentConversation;
    private CancellationTokenSource? _attachmentCancellation;
    private string? _attachmentMessage;
    private bool _isExtractingAttachments;

    public ReadOnlyObservableCollection<AttachmentListItem> Attachments { get; }
    public bool CanManageAttachments => !_disposed && !IsBusy && _conversation is not null;
    public bool IsExtractingAttachments => _isExtractingAttachments;
    public string? AttachmentMessage
    {
        get => _attachmentMessage;
        private set => Set(ref _attachmentMessage, value);
    }

    public async Task AddAttachmentsAsync(IReadOnlyList<string> selectedFiles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedFiles);
        using var operation = await EnterOperationAsync(cancellationToken);
        if (_conversation is null)
        {
            throw new InvalidOperationException("There is no active conversation.");
        }

        // Snapshot only the maximum useful number of selections, plus one to detect overflow.
        var files = selectedFiles.Take(_attachments.Limits.MaxCount + 1).ToArray();
        using var extraction = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        await PublishAsync(() =>
        {
            _attachmentCancellation = extraction;
            Set(ref _isExtractingAttachments, true, nameof(IsExtractingAttachments));
            AttachmentMessage = null;
        });
        try
        {
            foreach (var path in files)
            {
                if (extraction.IsCancellationRequested)
                {
                    break;
                }
                var name = SelectedFileName(path);
                var pending = _attachments.AddAsync(name, token =>
                    ValueTask.FromResult<Stream>(OpenSelectedFile(path, token)), extraction.Token);
                await PublishAsync(RefreshAttachments);
                await pending.ConfigureAwait(false);
                await PublishAsync(RefreshAttachments);
            }
        }
        catch (AttachmentLimitException ex)
        {
            await PublishAsync(() => AttachmentMessage = ex.Message);
        }
        finally
        {
            await PublishAsync(() =>
            {
                _attachmentCancellation = null;
                Set(ref _isExtractingAttachments, false, nameof(IsExtractingAttachments));
                RefreshAttachments();
            });
        }
    }

    public void CancelAttachmentExtraction() => _attachmentCancellation?.Cancel();

    public async Task RemoveAttachmentAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        _attachments.Remove(id);
        await PublishAsync(() =>
        {
            AttachmentMessage = null;
            RefreshAttachments();
        });
    }

    public async Task SetAttachmentIncludedAsync(Guid id, bool included, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        _attachments.SetIncluded(id, included);
        await PublishAsync(RefreshAttachments);
    }

    private IReadOnlyList<HostContextItem>? PrepareAttachmentContext(ChatConversation conversation,
        IReadOnlyList<HostContextItem>? requestContext)
    {
        var references = _attachments.CreateRequestContext().Items;
        if (references.Count == 0)
        {
            return requestContext;
        }
        var combined = (requestContext ?? []).Concat(references).ToArray();
        var existing = conversation.Context;
        // Preflight with the same combined budget used by ChatConversation, before clearing the draft.
        _ = new HostContextSnapshot(existing.Items.Concat(combined).ToArray(), existing.Budget);
        return combined;
    }

    private void RefreshAttachments()
    {
        var snapshot = _attachments.Snapshot;
        for (var index = 0; index < snapshot.Count; index++)
        {
            var item = new AttachmentListItem(snapshot[index]);
            if (index == _attachmentRows.Count)
            {
                _attachmentRows.Add(item);
            }
            else if (_attachmentRows[index] != item)
            {
                _attachmentRows[index] = item;
            }
        }
        while (_attachmentRows.Count > snapshot.Count)
        {
            _attachmentRows.RemoveAt(_attachmentRows.Count - 1);
        }
    }

    private void ClearAttachments()
    {
        _attachments.Clear();
        _attachmentRows.Clear();
        AttachmentMessage = null;
        _attachmentConversation = null;
    }

    private static string SelectedFileName(string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 ||
            name.Any(c => c is '/' or '\\' or ':' || char.IsControl(c)) || name is "." or "..")
        {
            throw new InvalidOperationException("The selection does not have a supported local file name.");
        }
        return name;
    }

    private static FileStream OpenSelectedFile(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Reject network/device namespaces before querying any file metadata.
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            throw new IOException("The selection must be a file on a local drive.");
        }
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (root is not { Length: 3 } || root[1] != ':' || full.AsSpan(2).Contains(':') ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom))
        {
            throw new IOException("The selection must be a file on a local drive.");
        }
        var candidate = root;
        foreach (var component in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            var stem = component.Split('.', 2)[0].ToUpperInvariant();
            if (component.EndsWith(' ') || component.EndsWith('.') || stem is "CON" or "PRN" or "AUX" or "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                 "123456789¹²³".Contains(stem[3])))
            {
                throw new IOException("Device paths are unsupported.");
            }
            candidate = Path.Combine(candidate, component);
            var attributes = File.GetAttributes(candidate);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 ||
                (candidate == full && attributes.HasFlag(FileAttributes.Directory)))
            {
                throw new IOException("The selection must be a regular file with local content.");
            }
        }
        return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }
}

public sealed record AttachmentListItem
{
    internal AttachmentListItem(AttachmentSnapshot snapshot)
    {
        Id = snapshot.Id;
        Name = snapshot.Source.DisplayName;
        Included = snapshot.IncludeInNextRequest;
        IsReady = snapshot.Status == AttachmentExtractionStatus.Ready;
        Status = snapshot.Status;
        StatusText = snapshot.Status switch
        {
            AttachmentExtractionStatus.Extracting => "Extracting…",
            AttachmentExtractionStatus.Ready when snapshot.ExcerptLength < snapshot.ExtractedText!.Length =>
                $"Excerpt · {snapshot.ExcerptLength} of {snapshot.ExtractedText.Length} characters",
            AttachmentExtractionStatus.Ready => "Ready",
            _ => snapshot.Diagnostic!.Message
        };
    }
    public Guid Id { get; }
    public string Name { get; }
    public bool Included { get; }
    public bool IsReady { get; }
    public AttachmentExtractionStatus Status { get; }
    public string StatusText { get; }
}
