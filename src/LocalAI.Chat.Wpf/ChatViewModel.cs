using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LocalAI.Core.Abstractions;
using LocalAI.Core.Attachments;
using LocalAI.Core.Context;
using LocalAI.Core.Conversation;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;

namespace LocalAI.Chat.Wpf;

public enum ChatViewState
{
    Ready,
    Generating,
    Cancelling,
    Completed,
    Cancelled,
    Truncated,
    Failed,
    PersistenceFaulted
}

public sealed class ChatMessageItem : INotifyPropertyChanged
{
    private string _content;
    private bool _isIncomplete;
    private string? _statusText;
    private string? _modelName;
    private string? _profileIdentity;
    private DateTimeOffset? _timestampUtc;

    public ChatMessageItem(ChatRole role, string content, bool isReasoning = false)
    {
        Role = role;
        _content = content;
        IsReasoning = isReasoning;
    }

    public ChatRole Role { get; }
    public bool IsReasoning { get; }
    public bool IsUser => Role == ChatRole.User && !IsReasoning;
    public bool IsAssistant => Role == ChatRole.Assistant && !IsReasoning;
    public string SpeakerLabel => IsReasoning ? "Reasoning" : IsUser ? "You" : "Assistant";
    public string? ModelName
    {
        get => _modelName;
        set
        {
            if (_modelName == value) return;
            _modelName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ModelName)));
        }
    }
    public string? ProfileIdentity
    {
        get => _profileIdentity;
        set
        {
            if (_profileIdentity == value) return;
            _profileIdentity = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProfileIdentity)));
        }
    }
    public DateTimeOffset? TimestampUtc
    {
        get => _timestampUtc;
        set
        {
            if (_timestampUtc == value) return;
            _timestampUtc = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimestampUtc)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimestampLabel)));
        }
    }
    public string? TimestampLabel => TimestampUtc?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public bool IsIncomplete
    {
        get => _isIncomplete;
        set
        {
            if (_isIncomplete == value) return;
            _isIncomplete = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsIncomplete)));
        }
    }
    public string? StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText == value) return;
            _statusText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        }
    }
    public string Content
    {
        get => _content;
        set
        {
            if (_content == value) return;
            _content = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Content)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class ChatViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly IStreamingChatProvider _provider;
    private readonly IConversationStore? _store;
    private readonly IAiProfileStore? _profileStore;
    private readonly ProfileResolutionDefaults? _hostDefaults;
    private readonly SynchronizationContext _uiContext;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private ChatConversation? _conversation;
    private CancellationTokenSource? _sendCts;
    private string _inputText = string.Empty;
    private ChatViewState _state = ChatViewState.Ready;
    private string? _errorMessage;
    private string? _selectedModel;
    private AiProfile? _selectedProfile;
    private bool _disposed;
    private readonly object _lifecycleGate = new();
    private readonly OperationCoordinator _coordinator;
    private readonly bool _ownsCoordinator;
    private Task? _activeSendTask;
    private Task? _shutdownTask;
    private bool _initializing;
    private string _providerStatus = "Not checked";
    private string _modelAvailability = "Unknown";
    private UsageMetrics? _lastUsage;
    private TimingMetrics? _lastTiming;
    private long _generationId;
    private long _cancelledGenerationId;
    private bool _synchronizingProfiles;
    private readonly Func<CancellationToken, Task>? _hostNewConversation;
    private readonly Func<AiProfile, CancellationToken, Task>? _hostProfileSelection;
    private readonly Func<CancellationToken, Task>? _conversationChanged;
    private readonly Func<OperationCoordinator.OperationLease, Task>? _hostBeforeSend;

    public ChatViewModel(
        IStreamingChatProvider provider,
        IConversationStore? store = null,
        IAiProfileStore? profileStore = null,
        ProfileResolutionDefaults? hostDefaults = null,
        OperationCoordinator? coordinator = null,
        Func<CancellationToken, Task>? hostNewConversation = null,
        Func<AiProfile, CancellationToken, Task>? hostProfileSelection = null,
        Func<CancellationToken, Task>? conversationChanged = null,
        Func<OperationCoordinator.OperationLease, Task>? hostBeforeSend = null,
        AttachmentLimits? attachmentLimits = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _store = store;
        _profileStore = profileStore;
        _hostDefaults = hostDefaults;
        _coordinator = coordinator ?? new OperationCoordinator();
        _ownsCoordinator = coordinator is null;
        _hostNewConversation = hostNewConversation;
        _hostProfileSelection = hostProfileSelection;
        _conversationChanged = conversationChanged;
        _hostBeforeSend = hostBeforeSend;
        _attachments = new AttachmentSession(attachmentLimits);
        Attachments = new ReadOnlyObservableCollection<AttachmentListItem>(_attachmentRows);
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _coordinator.PropertyChanged += CoordinatorPropertyChanged;

        SendCommand = new AsyncCommand(SendAsync, () => CanSend, ShowError);
        CancelCommand = new RelayCommand(Cancel, () => IsGenerating && !_disposed);
        NewConversationCommand = new AsyncCommand(() => NewConversationAsync(), () => !IsGenerating && !_disposed, ShowError);
        RecoverCommand = new AsyncCommand(RecoverAsync, () => State == ChatViewState.PersistenceFaulted && !_disposed, ShowError);
        RefreshProviderCommand = new AsyncCommand(RefreshProviderAsync, () => !_disposed && !IsBusy, ShowError);
    }

    public ObservableCollection<ChatMessageItem> Messages { get; } = new();
    public ObservableCollection<AiProfile> Profiles { get; } = new();
    public ICommand SendCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand NewConversationCommand { get; }
    public ICommand RecoverCommand { get; }
    public ICommand RefreshProviderCommand { get; }

    public string InputText
    {
        get => _inputText;
        set
        {
            if (Set(ref _inputText, value))
            {
                (SendCommand as AsyncCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    public ChatViewState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsGenerating));
            OnPropertyChanged(nameof(CanSend));
            RaiseCommandState();
            (RefreshProviderCommand as AsyncCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => Set(ref _errorMessage, value);
    }

    public AiProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (Set(ref _selectedProfile, value))
            {
                OnPropertyChanged(nameof(ProfileLabel));
            }
        }
    }

    public string? SelectedModel
    {
        get => _selectedModel;
        private set => Set(ref _selectedModel, value);
    }

    public string ProviderStatus
    {
        get => _providerStatus;
        private set => Set(ref _providerStatus, value);
    }

    public string ModelAvailability
    {
        get => _modelAvailability;
        private set => Set(ref _modelAvailability, value);
    }

    public UsageMetrics? LastUsage
    {
        get => _lastUsage;
        private set => Set(ref _lastUsage, value);
    }

    public TimingMetrics? LastTiming
    {
        get => _lastTiming;
        private set => Set(ref _lastTiming, value);
    }

    public string ProfileLabel => SelectedProfile?.Name ?? "Default";
    public string? RestoredProfileProvenance { get; private set; }
    public bool IsInitializing => _initializing;
    public bool IsSynchronizingProfiles => _synchronizingProfiles;
    public bool IsGenerating => State is ChatViewState.Generating or ChatViewState.Cancelling;
    public bool IsBusy => _initializing || IsGenerating || _coordinator.IsBusy;
    public bool CanSend => !_disposed && !IsBusy && State != ChatViewState.PersistenceFaulted && !string.IsNullOrWhiteSpace(InputText) && _conversation is not null;
    public Guid? ConversationId => _conversation?.ConversationId;

    public async Task ReplaceContextAsync(IEnumerable<HostContextItem> context, ContextBudget? budget = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var operation = await EnterOperationAsync(cancellationToken);
        var conversation = _conversation ?? throw new InvalidOperationException("The conversation is not initialized.");
        conversation.ReplaceContext(context, budget);
    }

    /// <summary>Assigns context while the caller retains the shared host operation lease.</summary>
    public Task ReplaceContextAsync(
        IEnumerable<HostContextItem> context,
        OperationCoordinator.OperationLease operation,
        ContextBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operation);
        _coordinator.ValidateLease(operation);
        var conversation = _conversation ?? throw new InvalidOperationException("The conversation is not initialized.");
        conversation.ReplaceContext(context, budget);
        return Task.CompletedTask;
    }

    public async Task RemoveContextAsync(Guid contextId, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        var conversation = _conversation ?? throw new InvalidOperationException("The conversation is not initialized.");
        conversation.RemoveContext(contextId);
    }

    public Task ClearContextAsync(CancellationToken cancellationToken = default) =>
        ReplaceContextAsync([], cancellationToken: cancellationToken);

    private async Task RefreshProviderAsync()
    {
        using var operation = await EnterOperationAsync(_lifetimeCts.Token);
        await RefreshProviderStatusAsync(operation.Token);
    }

    public async Task InitializeAsync(Guid? conversationId = null, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        await InitializeCoreAsync(conversationId, operation.Token);
    }

    public Task InitializeAsync(Guid? conversationId, CancellationToken cancellationToken, OperationCoordinator.OperationLease operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _coordinator.ValidateLease(operation);
        return InitializeCoreAsync(conversationId, operation.Token);
    }

    private async Task InitializeCoreAsync(Guid? conversationId, CancellationToken cancellationToken)
    {
        _initializing = true;
        OnPropertyChanged(nameof(IsBusy));
        try
        {
            await PublishAsync(() => ErrorMessage = null);
            if (_profileStore is not null)
            {
                var profiles = await _profileStore.ListProfilesAsync(cancellationToken);
                await PublishAsync(() =>
                {
                    Profiles.Clear();
                    foreach (var profile in profiles) Profiles.Add(profile);
                    SelectedProfile = Profiles.FirstOrDefault(profile => profile.IsDefault) ?? Profiles.FirstOrDefault();
                });
            }

            ChatConversation conversation;
            if (conversationId.HasValue)
            {
                if (_store is null) throw new InvalidOperationException("A conversation store is required for restoration.");
                conversation = await ChatConversation.RestoreAsync(_provider, _store, conversationId.Value, cancellationToken);
            }
            else if (_store is not null)
            {
                var existing = await _store.ListConversationsAsync(cancellationToken);
                if (existing.Count > 0)
                {
                    conversation = await ChatConversation.RestoreAsync(_provider, _store, existing[0].Id, cancellationToken);
                }
                else if (_profileStore is not null && SelectedProfile is not null)
                {
                    conversation = await ChatConversation.CreateFromProfileAsync(
                        _provider, _store, _profileStore, SelectedProfile.Id, providerDefaults: _hostDefaults, cancellationToken: cancellationToken);
                }
                else
                {
                    conversation = await ChatConversation.CreateAsync(_provider, _store, cancellationToken: cancellationToken);
                }
            }
            else
            {
                conversation = SelectedProfile is null
                    ? new ChatConversation(_provider)
                    : ChatConversation.FromProfile(_provider, SelectedProfile);
            }

            var previousConversation = _conversation;
            _conversation = conversation;
            await PublishAsync(() => ApplyRestoredProfileProvenance(conversation));
            await PublishAsync(RefreshFromConversation);
            await RefreshProviderStatusAsync(cancellationToken);
            if (previousConversation is not null && !ReferenceEquals(previousConversation, conversation))
            {
                previousConversation.Dispose();
            }
        }
        finally
        {
            _initializing = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    public async Task SelectProfileAsync(AiProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_hostProfileSelection is not null)
        {
            await _hostProfileSelection(profile, cancellationToken);
            return;
        }
        using var operation = await EnterOperationAsync(cancellationToken);
        if (IsGenerating) throw new InvalidOperationException("Profiles can only change for a new conversation.");
        var previousProfile = SelectedProfile;
        var previousConversation = _conversation;
        try
        {
            var replacement = await CreateConversationForProfileAsync(profile, operation.Token);
            _conversation = replacement;
            await PublishAsync(() =>
            {
                SelectedProfile = profile;
                RestoredProfileProvenance = null;
                OnPropertyChanged(nameof(RestoredProfileProvenance));
            });
            previousConversation?.Dispose();
            await PublishAsync(RefreshFromConversation);
            await RefreshProviderStatusAsync(operation.Token);
        }
        catch
        {
            await PublishAsync(() => SelectedProfile = previousProfile);
            throw;
        }
    }

    public async Task RefreshProfilesAsync(CancellationToken cancellationToken = default)
    {
        if (_profileStore is null) return;
        using var operation = await EnterOperationAsync(cancellationToken);
        var profiles = await _profileStore.ListProfilesAsync(operation.Token);
        _synchronizingProfiles = true;
        OnPropertyChanged(nameof(IsSynchronizingProfiles));
        try
        {
            await PublishAsync(() =>
            {
                var selectedId = SelectedProfile?.Id;
                Profiles.Clear();
                foreach (var profile in profiles) Profiles.Add(profile);
                SelectedProfile = selectedId is Guid id
                    ? Profiles.FirstOrDefault(profile => profile.Id == id)
                    : Profiles.FirstOrDefault(profile => profile.IsDefault) ?? Profiles.FirstOrDefault();
            });
        }
        finally
        {
            _synchronizingProfiles = false;
            OnPropertyChanged(nameof(IsSynchronizingProfiles));
        }
    }

    public Task SendAsync() => SendAsync(null);

    public Task SendAsync(IReadOnlyList<HostContextItem>? requestContext, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_coordinator.IsBusy) throw new InvalidOperationException("Another host operation is already in progress.");
        var contextSnapshot = requestContext?.ToArray();
        lock (_lifecycleGate)
        {
            if (_activeSendTask is not null) throw new InvalidOperationException("A generation is already in progress.");
            _activeSendTask = SendCoreAsync(contextSnapshot, cancellationToken);
            return ObserveSendAsync(_activeSendTask);
        }
    }

    private async Task ObserveSendAsync(Task task)
    {
        try { await task; }
        finally
        {
            lock (_lifecycleGate)
            {
                if (ReferenceEquals(_activeSendTask, task)) _activeSendTask = null;
            }
            if (_conversationChanged is not null && !_disposed)
            {
                await _conversationChanged(CancellationToken.None);
            }
        }
    }

    private async Task SendCoreAsync(IReadOnlyList<HostContextItem>? requestContext, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        using var operation = await EnterOperationAsync(cancellationToken);
        if (_hostBeforeSend is not null) await _hostBeforeSend(operation.Lease).ConfigureAwait(false);
        var conversation = _conversation ?? throw new InvalidOperationException("The conversation is not initialized.");
        var userText = InputText.Trim();
        if (userText.Length == 0 || IsGenerating) return;

        requestContext = PrepareAttachmentContext(conversation, requestContext);
        operation.Token.ThrowIfCancellationRequested();
        InputText = string.Empty;
        var generationId = Interlocked.Increment(ref _generationId);
        Volatile.Write(ref _cancelledGenerationId, 0);
        using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        _sendCts = sendCts;
        await PublishAsync(() =>
        {
            _attachments.ClearInclusions();
            RefreshAttachments();
            ErrorMessage = null;
            State = ChatViewState.Generating;
        });
        var assistant = new ChatMessageItem(ChatRole.Assistant, string.Empty);
        var profileIdentity = SelectedProfile?.Name ?? RestoredProfileProvenance;
        ChatMessageItem? reasoning = null;
        await PublishAsync(() =>
        {
            Messages.Add(new ChatMessageItem(ChatRole.User, userText)
            {
                ModelName = conversation.Model,
                ProfileIdentity = profileIdentity,
                TimestampUtc = DateTimeOffset.UtcNow
            });
            Messages.Add(assistant);
        });

        try
        {
            await foreach (var update in conversation.StreamAsync(userText, sendCts.Token, requestContext))
            {
                if (update is ConversationDelta delta)
                {
                    if (Volatile.Read(ref _generationId) != generationId
                        || Volatile.Read(ref _cancelledGenerationId) == generationId)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(delta.Content))
                    {
                        await PublishAsync(() =>
                        {
                            if (IsCurrentGeneration(generationId)) assistant.Content += delta.Content;
                        });
                    }
                    if (!string.IsNullOrEmpty(delta.Reasoning))
                    {
                        reasoning ??= new ChatMessageItem(ChatRole.Assistant, string.Empty, isReasoning: true) { StatusText = "Reasoning" };
                        await PublishAsync(() =>
                        {
                            if (!IsCurrentGeneration(generationId)) return;
                            if (!Messages.Contains(reasoning)) Messages.Add(reasoning);
                            reasoning.Content += delta.Reasoning;
                        });
                    }
                }
                else if (update is ConversationTurnCompleted completed)
                {
                    if (!completed.Result.IsSuccess)
                    {
                        await PublishAsync(() =>
                        {
                            LastUsage = completed.Result.Usage;
                            LastTiming = completed.Result.Timing;
                            assistant.ModelName = completed.Result.Model ?? conversation.Model;
                            assistant.ProfileIdentity = profileIdentity;
                            assistant.TimestampUtc = DateTimeOffset.UtcNow;
                            ErrorMessage = completed.Result.ErrorMessage ?? "The response did not complete successfully.";
                            assistant.IsIncomplete = true;
                            assistant.StatusText = completed.Result.Outcome switch
                            {
                                ConversationTurnOutcome.Cancelled => "Incomplete — cancelled",
                                ConversationTurnOutcome.LengthLimited => "Incomplete — truncated",
                                ConversationTurnOutcome.PersistenceFailed => "Persistence fault — recovery required",
                                _ => "Incomplete — failed"
                            };
                            State = completed.Result.Outcome switch
                            {
                                ConversationTurnOutcome.Cancelled => ChatViewState.Cancelled,
                                ConversationTurnOutcome.LengthLimited => ChatViewState.Truncated,
                                ConversationTurnOutcome.PersistenceFailed => ChatViewState.PersistenceFaulted,
                                _ => ChatViewState.Failed
                            };
                        });
                    }
                    else
                    {
                        await PublishAsync(() =>
                        {
                            LastUsage = completed.Result.Usage;
                            LastTiming = completed.Result.Timing;
                            assistant.ModelName = completed.Result.Model ?? conversation.Model;
                            assistant.ProfileIdentity = profileIdentity;
                            assistant.TimestampUtc = DateTimeOffset.UtcNow;
                            State = ChatViewState.Completed;
                        });
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            await PublishAsync(() =>
            {
                assistant.IsIncomplete = true;
                assistant.StatusText = "Incomplete — cancelled";
                State = ChatViewState.Cancelled;
            });
        }
        catch (Exception ex)
        {
            await PublishAsync(() =>
            {
                ErrorMessage = ex.Message;
                assistant.IsIncomplete = true;
                assistant.StatusText = conversation.State == ConversationState.PersistenceFaulted
                    ? "Persistence fault — recovery required"
                    : "Incomplete — failed";
                State = conversation.State == ConversationState.PersistenceFaulted
                    ? ChatViewState.PersistenceFaulted
                    : ChatViewState.Failed;
            });
        }
        finally
        {
            if (ReferenceEquals(_sendCts, sendCts))
            {
                _sendCts = null;
            }
            await PublishAsync(() =>
            {
                SelectedModel = conversation.Model;
                if (State == ChatViewState.Generating || State == ChatViewState.Cancelling) State = ChatViewState.Ready;
                RaiseCommandState();
            });
        }
    }

    public void Cancel()
    {
        if (_disposed || !IsGenerating) return;
        var generationId = Volatile.Read(ref _generationId);
        Volatile.Write(ref _cancelledGenerationId, generationId);
        State = ChatViewState.Cancelling;
        _sendCts?.Cancel();
    }

    public async Task NewConversationAsync(CancellationToken cancellationToken = default)
    {
        if (_hostNewConversation is not null)
        {
            await _hostNewConversation(cancellationToken);
            return;
        }
        using var operation = await EnterOperationAsync(cancellationToken);
        if (IsGenerating) throw new InvalidOperationException("Wait for the active response to finish or cancel it first.");
        var previous = _conversation;
        var replacement = await CreateConversationForProfileAsync(SelectedProfile, operation.Token);
        _conversation = replacement;
        previous?.Dispose();
        RestoredProfileProvenance = null;
        await PublishAsync(RefreshFromConversation);
        await RefreshProviderStatusAsync(operation.Token);
    }

    private async Task<ChatConversation> CreateConversationForProfileAsync(AiProfile? profile, CancellationToken cancellationToken)
    {
        if (_store is not null)
        {
            if (_profileStore is not null && profile is not null)
            {
                return await ChatConversation.CreateFromProfileAsync(_provider, _store, _profileStore, profile.Id, providerDefaults: _hostDefaults, cancellationToken: cancellationToken);
            }

            return await ChatConversation.CreateAsync(_provider, _store, cancellationToken: cancellationToken);
        }

        return profile is null ? new ChatConversation(_provider) : ChatConversation.FromProfile(_provider, profile);
    }

    public async Task RecoverAsync()
    {
        using var operation = await EnterOperationAsync(_lifetimeCts.Token);
        if (_conversation is null) return;
        await _conversation.RecoverAsync(operation.Token);
        await PublishAsync(RefreshFromConversation);
        State = ChatViewState.Ready;
        ErrorMessage = null;
    }

    public ValueTask DisposeAsync()
    {
        Task shutdownTask;
        lock (_lifecycleGate)
        {
            if (_shutdownTask is not null)
            {
                return new ValueTask(_shutdownTask);
            }
            _disposed = true;
            _shutdownTask = ShutdownOwnedAsync();
            shutdownTask = _shutdownTask;
        }
        return new ValueTask(shutdownTask);
    }

    public async Task DisposeUnderLeaseAsync(OperationCoordinator.OperationLease operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _coordinator.ValidateLease(operation);
        lock (_lifecycleGate)
        {
            if (_shutdownTask is null)
            {
                _disposed = true;
                _shutdownTask = ShutdownCoreAsync();
            }
        }
        await _shutdownTask.ConfigureAwait(false);
    }

    private async Task ShutdownOwnedAsync()
    {
        if (_ownsCoordinator) _coordinator.CloseAdmission();
        await _coordinator.DrainAsync().ConfigureAwait(false);
        await ShutdownCoreAsync().ConfigureAwait(false);
        if (_ownsCoordinator) _coordinator.Dispose();
    }

    private async Task ShutdownCoreAsync()
    {
        _lifetimeCts.Cancel();
        _sendCts?.Cancel();
        Task? active;
        lock (_lifecycleGate) active = _activeSendTask;
        if (active is not null) await active.ConfigureAwait(false);
        _sendCts?.Dispose();
        _conversation?.Dispose();
        await PublishAsync(ClearAttachments).ConfigureAwait(false);
        RaiseCommandState();
        _lifetimeCts.Dispose();
        _coordinator.PropertyChanged -= CoordinatorPropertyChanged;
    }

    private void RefreshFromConversation()
    {
        if (_conversation is null) return;
        if (!ReferenceEquals(_attachmentConversation, _conversation))
        {
            ClearAttachments();
            _attachmentConversation = _conversation;
        }
        Messages.Clear();
        if (_conversation.IsPersistent && _conversation.TurnEvidence.Count > 0)
        {
            foreach (var turn in _conversation.TurnEvidence.OrderBy(turn => turn.Sequence))
            {
                var profileIdentity = SelectedProfile?.Name ?? RestoredProfileProvenance;
                Messages.Add(new ChatMessageItem(ChatRole.User, turn.UserMessage)
                {
                    ModelName = turn.Model ?? _conversation.Model,
                    ProfileIdentity = profileIdentity,
                    TimestampUtc = turn.CreatedAtUtc
                });
                if (turn.AssistantMessage is not null)
                {
                    Messages.Add(new ChatMessageItem(ChatRole.Assistant, turn.AssistantMessage)
                    {
                        ModelName = turn.Model ?? _conversation.Model,
                        ProfileIdentity = profileIdentity,
                        TimestampUtc = turn.CompletedAtUtc
                    });
                }
                else if (!string.IsNullOrEmpty(turn.PartialContent))
                {
                    Messages.Add(new ChatMessageItem(ChatRole.Assistant, turn.PartialContent)
                    {
                        ModelName = turn.Model ?? _conversation.Model,
                        ProfileIdentity = profileIdentity,
                        TimestampUtc = turn.CompletedAtUtc,
                        IsIncomplete = true,
                        StatusText = turn.Outcome switch
                        {
                            ConversationTurnOutcome.Cancelled => "Incomplete — cancelled",
                            ConversationTurnOutcome.LengthLimited => "Incomplete — truncated",
                            _ => "Incomplete — failed"
                        }
                    });
                }
            }
        }
        else
        {
            foreach (var message in _conversation.History.Where(message => message.Role is ChatRole.User or ChatRole.Assistant))
            {
                Messages.Add(new ChatMessageItem(message.Role, message.Content)
                {
                    ModelName = _conversation.Model,
                    ProfileIdentity = SelectedProfile?.Name ?? RestoredProfileProvenance
                });
            }
        }
        SelectedModel = _conversation.Model;
        State = _conversation.State == ConversationState.PersistenceFaulted
            ? ChatViewState.PersistenceFaulted
            : ChatViewState.Ready;
        RaiseCommandState();
    }

    private async Task PublishAsync(Action action)
    {
        if (SynchronizationContext.Current == _uiContext) action();
        else
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _uiContext.Post(_ =>
            {
                try { action(); completion.SetResult(); }
                catch (Exception ex) { completion.SetException(ex); }
            }, null);
            await completion.Task.ConfigureAwait(false);
        }
    }

    private bool IsCurrentGeneration(long generationId) =>
        Volatile.Read(ref _generationId) == generationId
        && Volatile.Read(ref _cancelledGenerationId) != generationId;

    private void RaiseCommandState()
    {
        (SendCommand as AsyncCommand)?.RaiseCanExecuteChanged();
        (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (NewConversationCommand as AsyncCommand)?.RaiseCanExecuteChanged();
        (RecoverCommand as AsyncCommand)?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanManageAttachments));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    public void ShowError(string message) => ErrorMessage = message;
    private void ShowError(Exception exception) => ErrorMessage = exception.Message;

    private async Task RefreshProviderStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            var health = await _provider.CheckHealthAsync(cancellationToken);
            bool? selectedModelAvailable = health.IsModelAvailable;
            if (!string.IsNullOrWhiteSpace(SelectedModel))
            {
                selectedModelAvailable = await _provider.IsModelAvailableAsync(SelectedModel, cancellationToken);
            }
            await PublishAsync(() =>
            {
                ProviderStatus = health.IsReachable ? "Reachable" : "Unavailable";
                ModelAvailability = selectedModelAvailable switch { true => "Available", false => "Unavailable", _ => "Unknown" };
                if (!health.IsReady && !string.IsNullOrWhiteSpace(health.Message)) ErrorMessage = health.Message;
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await PublishAsync(() => { ProviderStatus = "Unavailable"; ModelAvailability = "Unknown"; ErrorMessage = ex.Message; });
        }
    }

    private async Task<OperationAdmission> EnterOperationAsync(CancellationToken cancellationToken)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeCts.Token);
        OperationCoordinator.OperationLease? lease = null;
        try
        {
            lease = await _coordinator.EnterAsync(linked.Token).ConfigureAwait(false);
            ThrowIfDisposed();
            return new OperationAdmission(lease, linked);
        }
        catch
        {
            lease?.Dispose();
            linked.Dispose();
            throw;
        }
    }

    private void CoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _uiContext.Post(_ =>
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanSend));
            RaiseCommandState();
        }, null);
    }

    private void ApplyRestoredProfileProvenance(ChatConversation conversation)
    {
        RestoredProfileProvenance = conversation.ProfileId is Guid id
            ? $"Saved profile {id} revision {conversation.ProfileRevision?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}"
            : null;
        OnPropertyChanged(nameof(RestoredProfileProvenance));
        if (conversation.ProfileId is Guid profileId)
        {
            SelectedProfile = Profiles.FirstOrDefault(profile => profile.Id == profileId);
        }
    }

    private sealed class OperationAdmission : IDisposable
    {
        private readonly OperationCoordinator.OperationLease _lease;
        private readonly CancellationTokenSource _linked;
        public OperationAdmission(OperationCoordinator.OperationLease lease, CancellationTokenSource linked) { _lease = lease; _linked = linked; Token = lease.Token; }
        public CancellationToken Token { get; }
        public OperationCoordinator.OperationLease Lease => _lease;
        public void Dispose()
        {
            _linked.Dispose();
            _lease.Dispose();
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool>? _canExecute;
        public RelayCommand(Action execute, Func<bool>? canExecute = null) { _execute = execute; _canExecute = canExecute; }
        public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;
        public void Execute(object? parameter) => _execute();
        public event EventHandler? CanExecuteChanged;
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class AsyncCommand : ICommand
    {
        private readonly Func<Task> _execute;
        private readonly Func<bool>? _canExecute;
        private readonly Action<Exception>? _onError;
        private bool _running;
        public AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null, Action<Exception>? onError = null) { _execute = execute; _canExecute = canExecute; _onError = onError; }
        public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke() ?? true);
        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter)) return;
            _running = true; RaiseCanExecuteChanged();
            try { await _execute().ConfigureAwait(true); }
            catch (Exception ex) { _onError?.Invoke(ex); }
            finally { _running = false; RaiseCanExecuteChanged(); }
        }
        public event EventHandler? CanExecuteChanged;
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
