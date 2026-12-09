using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LocalAI.Core.Abstractions;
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

    public ChatMessageItem(ChatRole role, string content, bool isReasoning = false)
    {
        Role = role;
        _content = content;
        IsReasoning = isReasoning;
    }

    public ChatRole Role { get; }
    public bool IsReasoning { get; }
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

public sealed class ChatViewModel : INotifyPropertyChanged, IAsyncDisposable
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
    private Task? _activeSendTask;
    private string _providerStatus = "Not checked";
    private string _modelAvailability = "Unknown";
    private UsageMetrics? _lastUsage;
    private TimingMetrics? _lastTiming;

    public ChatViewModel(
        IStreamingChatProvider provider,
        IConversationStore? store = null,
        IAiProfileStore? profileStore = null,
        ProfileResolutionDefaults? hostDefaults = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _store = store;
        _profileStore = profileStore;
        _hostDefaults = hostDefaults;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();

        SendCommand = new AsyncCommand(SendAsync, () => CanSend, ShowError);
        CancelCommand = new RelayCommand(Cancel, () => IsGenerating && !_disposed);
        NewConversationCommand = new AsyncCommand(() => NewConversationAsync(), () => !IsGenerating && !_disposed, ShowError);
        RecoverCommand = new AsyncCommand(RecoverAsync, () => State == ChatViewState.PersistenceFaulted && !_disposed, ShowError);
    }

    public ObservableCollection<ChatMessageItem> Messages { get; } = new();
    public ObservableCollection<AiProfile> Profiles { get; } = new();
    public ICommand SendCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand NewConversationCommand { get; }
    public ICommand RecoverCommand { get; }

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
    public bool IsGenerating => State is ChatViewState.Generating or ChatViewState.Cancelling;
    public bool CanSend => !_disposed && !IsGenerating && !string.IsNullOrWhiteSpace(InputText) && _conversation is not null;
    public Guid? ConversationId => _conversation?.ConversationId;

    public async Task InitializeAsync(Guid? conversationId = null, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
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

        await RefreshProviderStatusAsync(cancellationToken);

        if (conversationId.HasValue)
        {
            if (_store is null) throw new InvalidOperationException("A conversation store is required for restoration.");
            _conversation = await ChatConversation.RestoreAsync(_provider, _store, conversationId.Value, cancellationToken);
        }
        else if (_store is not null)
        {
            var existing = await _store.ListConversationsAsync(cancellationToken);
            if (existing.Count > 0)
            {
                _conversation = await ChatConversation.RestoreAsync(_provider, _store, existing[0].Id, cancellationToken);
            }
            else if (_profileStore is not null && SelectedProfile is not null)
            {
                _conversation = await ChatConversation.CreateFromProfileAsync(
                    _provider, _store, _profileStore, SelectedProfile.Id, providerDefaults: _hostDefaults, cancellationToken: cancellationToken);
            }
            else
            {
                _conversation = await ChatConversation.CreateAsync(_provider, _store, cancellationToken: cancellationToken);
            }
        }
        else
        {
            _conversation = SelectedProfile is null
                ? new ChatConversation(_provider)
                : ChatConversation.FromProfile(_provider, SelectedProfile);
        }

        await PublishAsync(RefreshFromConversation);
    }

    public async Task SelectProfileAsync(AiProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ThrowIfDisposed();
        if (IsGenerating) throw new InvalidOperationException("Profiles can only change for a new conversation.");
        var previousProfile = SelectedProfile;
        var previousConversation = _conversation;
        try
        {
            var replacement = await CreateConversationForProfileAsync(profile, cancellationToken);
            _conversation = replacement;
            await PublishAsync(() => SelectedProfile = profile);
            previousConversation?.Dispose();
            await PublishAsync(RefreshFromConversation);
        }
        catch
        {
            await PublishAsync(() => SelectedProfile = previousProfile);
            throw;
        }
    }

    public Task SendAsync()
    {
        ThrowIfDisposed();
        lock (_lifecycleGate)
        {
            if (_activeSendTask is not null) return _activeSendTask;
            _activeSendTask = SendCoreAsync();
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
        }
    }

    private async Task SendCoreAsync()
    {
        ThrowIfDisposed();
        var conversation = _conversation ?? throw new InvalidOperationException("The conversation is not initialized.");
        var userText = InputText.Trim();
        if (userText.Length == 0 || IsGenerating) return;

        InputText = string.Empty;
        await PublishAsync(() =>
        {
            ErrorMessage = null;
            State = ChatViewState.Generating;
        });
        _sendCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        var assistant = new ChatMessageItem(ChatRole.Assistant, string.Empty);
        ChatMessageItem? reasoning = null;
        await PublishAsync(() =>
        {
            Messages.Add(new ChatMessageItem(ChatRole.User, userText));
            Messages.Add(assistant);
        });

        try
        {
            await foreach (var update in conversation.StreamAsync(userText, _sendCts.Token))
            {
                if (update is ConversationDelta delta)
                {
                    if (!string.IsNullOrEmpty(delta.Content))
                    {
                        await PublishAsync(() => assistant.Content += delta.Content);
                    }
                    if (!string.IsNullOrEmpty(delta.Reasoning))
                    {
                        reasoning ??= new ChatMessageItem(ChatRole.Assistant, string.Empty, isReasoning: true) { StatusText = "Reasoning" };
                        await PublishAsync(() =>
                        {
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
                            State = ChatViewState.Completed;
                        });
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            await PublishAsync(() => State = ChatViewState.Cancelled);
        }
        catch (Exception ex)
        {
            await PublishAsync(() =>
            {
                ErrorMessage = ex.Message;
                State = conversation.State == ConversationState.PersistenceFaulted
                    ? ChatViewState.PersistenceFaulted
                    : ChatViewState.Failed;
            });
        }
        finally
        {
            _sendCts?.Dispose();
            _sendCts = null;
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
        State = ChatViewState.Cancelling;
        _sendCts?.Cancel();
    }

    public async Task NewConversationAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (IsGenerating) throw new InvalidOperationException("Wait for the active response to finish or cancel it first.");
        var previous = _conversation;
        _conversation = await CreateConversationForProfileAsync(SelectedProfile, cancellationToken);
        previous?.Dispose();
        await PublishAsync(RefreshFromConversation);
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
        ThrowIfDisposed();
        if (_conversation is null) return;
        await _conversation.RecoverAsync(_lifetimeCts.Token);
        await PublishAsync(RefreshFromConversation);
        State = ChatViewState.Ready;
        ErrorMessage = null;
    }

    public async ValueTask DisposeAsync()
    {
        Task? active;
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            active = _activeSendTask;
        }
        _lifetimeCts.Cancel();
        _sendCts?.Cancel();
        if (active is not null) await active;
        _sendCts?.Dispose();
        _conversation?.Dispose();
        _lifetimeCts.Dispose();
        RaiseCommandState();
    }

    private void RefreshFromConversation()
    {
        if (_conversation is null) return;
        Messages.Clear();
        foreach (var message in _conversation.History.Where(message => message.Role is ChatRole.User or ChatRole.Assistant))
        {
            Messages.Add(new ChatMessageItem(message.Role, message.Content));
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

    private void RaiseCommandState()
    {
        (SendCommand as AsyncCommand)?.RaiseCanExecuteChanged();
        (CancelCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (NewConversationCommand as AsyncCommand)?.RaiseCanExecuteChanged();
        (RecoverCommand as AsyncCommand)?.RaiseCanExecuteChanged();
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
            await PublishAsync(() =>
            {
                ProviderStatus = health.IsReachable ? "Reachable" : "Unavailable";
                ModelAvailability = health.IsModelAvailable switch { true => "Available", false => "Unavailable", _ => "Unknown" };
                if (!health.IsReady && !string.IsNullOrWhiteSpace(health.Message)) ErrorMessage = health.Message;
            });
        }
        catch (Exception ex)
        {
            await PublishAsync(() => { ProviderStatus = "Unavailable"; ModelAvailability = "Unknown"; ErrorMessage = ex.Message; });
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
