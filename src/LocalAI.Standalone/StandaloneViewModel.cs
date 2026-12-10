using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Models;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;

namespace LocalAI.Standalone;

public sealed class StandaloneViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly IConversationStore _store;
    private readonly IAiProfileStore _profiles;
    private readonly Func<Guid?, OperationCoordinator.OperationLease, Task<ChatViewModel>> _createChat;
    private readonly Func<AiProfile?, CancellationToken, Task<Guid>>? _createConversation;
    private readonly Func<ChatViewModel, OperationCoordinator.OperationLease, Task> _disposeChat;
    private readonly OperationCoordinator _coordinator;
    private readonly bool _ownsCoordinator;
    private readonly object _lifecycleGate = new();
    private Task? _shutdownTask;
    private bool _disposed;
    private string _searchText = string.Empty;
    private string? _errorMessage;
    private ConversationSummary? _selectedConversation;
    private AiProfile? _selectedProfile;
    private string _profileName = string.Empty;
    private string _profileDescription = string.Empty;
    private string _profileInstruction = string.Empty;
    private string _profileModel = string.Empty;
    private string _temperature = "0.1";
    private string _contextWindow = "4096";
    private string _maxOutputTokens = "2048";
    private string _keepAliveMinutes = "15";
    private string _settingsEndpoint;
    private string _settingsModel;
    private string _settingsInferenceDeadline;
    private string _settingsHealthDeadline;
    private string _settingsTemperature;
    private string _settingsContext;
    private string _settingsMaxOutput;
    private string _settingsKeepAlive;
    private bool _settingsDirty;
    private bool _refreshing;
    private readonly SynchronizationContext _uiContext;

    public StandaloneViewModel(IConversationStore store, IAiProfileStore profiles, StandaloneSettings settings,
        Func<Guid?, OperationCoordinator.OperationLease, Task<ChatViewModel>> createChat,
        Func<ChatViewModel, OperationCoordinator.OperationLease, Task> disposeChat,
        Func<AiProfile?, CancellationToken, Task<Guid>>? createConversation = null,
        OperationCoordinator? coordinator = null)
    {
        _store = store;
        _profiles = profiles;
        _createChat = createChat;
        _disposeChat = disposeChat;
        _createConversation = createConversation;
        _coordinator = coordinator ?? new OperationCoordinator();
        _ownsCoordinator = coordinator is null;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _coordinator.PropertyChanged += CoordinatorPropertyChanged;
        _settingsEndpoint = settings.Endpoint;
        _settingsModel = settings.DefaultModel;
        _settingsInferenceDeadline = settings.InferenceTimeoutSeconds.ToString();
        _settingsHealthDeadline = settings.HealthTimeoutSeconds.ToString();
        _settingsTemperature = settings.Options.Temperature?.ToString() ?? "0.1";
        _settingsContext = settings.Options.ContextWindow?.ToString() ?? "4096";
        _settingsMaxOutput = settings.Options.MaxOutputTokens?.ToString() ?? "2048";
        _settingsKeepAlive = ((int)(settings.Options.KeepAlive?.TotalMinutes ?? 15)).ToString();
    }

    public ObservableCollection<ConversationSummary> Conversations { get; } = [];
    public ObservableCollection<ConversationSummary> VisibleConversations { get; } = [];
    public ObservableCollection<AiProfile> Profiles { get; } = [];
    public ConversationSummary? SelectedConversation { get => _selectedConversation; set => Set(ref _selectedConversation, value); }
    public AiProfile? SelectedProfile { get => _selectedProfile; set { if (Set(ref _selectedProfile, value)) LoadProfile(value); } }
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) RefreshVisibleConversations(); } }
    public string? ErrorMessage { get => _errorMessage; private set => Set(ref _errorMessage, value); }
    public string ProfileName { get => _profileName; set => Set(ref _profileName, value); }
    public string ProfileDescription { get => _profileDescription; set => Set(ref _profileDescription, value); }
    public string ProfileInstruction { get => _profileInstruction; set => Set(ref _profileInstruction, value); }
    public string ProfileModel { get => _profileModel; set => Set(ref _profileModel, value); }
    public string Temperature { get => _temperature; set => Set(ref _temperature, value); }
    public string ContextWindow { get => _contextWindow; set => Set(ref _contextWindow, value); }
    public string MaxOutputTokens { get => _maxOutputTokens; set => Set(ref _maxOutputTokens, value); }
    public string KeepAliveMinutes { get => _keepAliveMinutes; set => Set(ref _keepAliveMinutes, value); }
    public string SettingsEndpoint { get => _settingsEndpoint; set => Set(ref _settingsEndpoint, value); }
    public string SettingsModel { get => _settingsModel; set => Set(ref _settingsModel, value); }
    public string SettingsInferenceDeadline { get => _settingsInferenceDeadline; set => Set(ref _settingsInferenceDeadline, value); }
    public string SettingsHealthDeadline { get => _settingsHealthDeadline; set => Set(ref _settingsHealthDeadline, value); }
    public string SettingsTemperature { get => _settingsTemperature; set => Set(ref _settingsTemperature, value); }
    public string SettingsContext { get => _settingsContext; set => Set(ref _settingsContext, value); }
    public string SettingsMaxOutput { get => _settingsMaxOutput; set => Set(ref _settingsMaxOutput, value); }
    public string SettingsKeepAlive { get => _settingsKeepAlive; set => Set(ref _settingsKeepAlive, value); }
    public bool SettingsDirty { get => _settingsDirty; private set => Set(ref _settingsDirty, value); }
    public bool IsBusy => _coordinator.IsBusy;
    public bool IsShuttingDown => _disposed;
    public bool IsRefreshing => _refreshing;
    public string ProfileRevisionText => SelectedProfile is null ? "No profile selected" : $"Saved revision {SelectedProfile.Revision}";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        await _store.InitializeAsync(cancellationToken);
        await RefreshCoreAsync(cancellationToken);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        await RefreshCoreAsync(cancellationToken);
    }

    private async Task RefreshCoreAsync(CancellationToken cancellationToken)
    {
        _refreshing = true;
        OnPropertyChanged(nameof(IsRefreshing));
        try
        {
            var conversations = await _store.ListConversationsAsync(cancellationToken);
            var profiles = await _profiles.ListProfilesAsync(cancellationToken);
            Conversations.Clear(); foreach (var item in conversations) Conversations.Add(item);
            Profiles.Clear(); foreach (var item in profiles) Profiles.Add(item);
            RefreshVisibleConversations();
            if (SelectedProfile is null) SelectedProfile = Profiles.FirstOrDefault(p => p.IsDefault) ?? Profiles.FirstOrDefault();
            if (SelectedConversation is not null) SelectedConversation = Conversations.FirstOrDefault(c => c.Id == SelectedConversation.Id);
        }
        finally
        {
            _refreshing = false;
            OnPropertyChanged(nameof(IsRefreshing));
        }
    }

    private async Task<OperationCoordinator.OperationLease> EnterOperationAsync(CancellationToken cancellationToken)
    {
        lock (_lifecycleGate) if (_disposed) throw new ObjectDisposedException(nameof(StandaloneViewModel));
        var operation = await _coordinator.EnterAsync(cancellationToken);
        lock (_lifecycleGate)
        {
            if (_disposed) { operation.Dispose(); throw new ObjectDisposedException(nameof(StandaloneViewModel)); }
            OnPropertyChanged(nameof(IsBusy));
        }
        return operation;
    }

    /* The following methods are serialized by the UI's shared operation gate through their callers. */
    private async Task RefreshAfterMutationAsync(CancellationToken cancellationToken) => await RefreshCoreAsync(cancellationToken);

    public async Task<ChatViewModel> OpenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        return await OpenCoreAsync(id, operation);
    }

    public async Task<ChatViewModel> OpenAndReplaceAsync(Guid id, ChatViewModel? previous, Action<ChatViewModel>? publish = null, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        var chat = await OpenCoreAsync(id, operation);
        try { publish?.Invoke(chat); }
        catch { await _disposeChat(chat, operation); throw; }
        if (previous is not null) await _disposeChat(previous, operation);
        return chat;
    }

    private async Task<ChatViewModel> OpenCoreAsync(Guid id, OperationCoordinator.OperationLease operation)
    {
        var summary = Conversations.FirstOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("Conversation was not found.");
        var chat = await _createChat(id, operation);
        SelectedConversation = summary;
        return chat;
    }

    public async Task<ChatViewModel> CreateNewAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        return await CreateNewCoreAsync(operation);
    }

    public async Task<ChatViewModel> CreateNewAndReplaceAsync(ChatViewModel? previous, AiProfile? profile = null, Action<ChatViewModel>? publish = null, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        var chat = await CreateNewCoreAsync(operation, profile);
        try { publish?.Invoke(chat); }
        catch { await _disposeChat(chat, operation); throw; }
        if (previous is not null) await _disposeChat(previous, operation);
        if (profile is not null) SelectedProfile = profile;
        return chat;
    }

    private async Task<ChatViewModel> CreateNewCoreAsync(OperationCoordinator.OperationLease operation, AiProfile? profile = null)
    {
        var id = _createConversation is null
            ? (await _store.CreateConversationAsync(new CreateConversationRequest { Title = "New conversation" }, operation.Token)).Id
            : await _createConversation(profile ?? SelectedProfile, operation.Token);
        await RefreshAfterMutationAsync(operation.Token);
        var chat = await _createChat(id, operation);
        SelectedConversation = Conversations.First(c => c.Id == id);
        return chat;
    }

    public async Task<ChatViewModel> DeleteAndReplaceAsync(Guid conversationId, ChatViewModel? previous, Action<ChatViewModel>? publish = null, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        var deletionCommitted = false;
        ChatViewModel? replacement = null;
        try
        {
            await _store.DeleteConversationAsync(conversationId, operation.Token);
            deletionCommitted = true;
            if (SelectedConversation?.Id == conversationId) SelectedConversation = null;
            await RefreshAfterMutationAsync(operation.Token);
            var next = Conversations.FirstOrDefault();
            replacement = next is null ? await CreateNewCoreAsync(operation) : await OpenCoreAsync(next.Id, operation);
            try
            {
                publish?.Invoke(replacement);
            }
            catch
            {
                await _disposeChat(replacement, operation);
                replacement = null;
                throw;
            }
            if (previous is not null) await _disposeChat(previous, operation);
            return replacement;
        }
        catch (Exception exception) when (deletionCommitted)
        {
            if (replacement is not null)
            {
                try { await _disposeChat(replacement, operation); } catch { }
            }
            throw new DeletionCommittedException(exception);
        }
    }

    public sealed class DeletionCommittedException : Exception
    {
        public DeletionCommittedException(Exception innerException) : base("Conversation deletion committed, but replacement publication or cleanup failed.", innerException) { }
    }

    public async Task RenameAsync(Guid conversationId, string title, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        await _store.RenameConversationAsync(conversationId, title, cancellationToken);
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task DeleteAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        await _store.DeleteConversationAsync(conversationId, cancellationToken);
        if (SelectedConversation?.Id == conversationId) SelectedConversation = null;
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task SaveProfileAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(ProfileName)) throw new ArgumentException("Profile name is required.");
        var request = new CreateAiProfileRequest { Name = ProfileName.Trim(), Description = ProfileDescription, SystemInstruction = ProfileInstruction, Model = BlankToNull(ProfileModel), Options = ParseOptions(), IsDefault = false };
        if (SelectedProfile is null)
        {
            SelectedProfile = await _profiles.CreateProfileAsync(request, cancellationToken);
        }
        else
        {
            SelectedProfile = await _profiles.UpdateProfileAsync(SelectedProfile.Id, SelectedProfile.Revision, new UpdateAiProfileRequest { Name = request.Name, Description = request.Description, SystemInstruction = request.SystemInstruction, Model = request.Model, Options = request.Options, IsDefault = SelectedProfile.IsDefault }, cancellationToken);
        }
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task DuplicateSelectedProfileAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        if (SelectedProfile is null) return;
        SelectedProfile = await _profiles.DuplicateProfileAsync(SelectedProfile.Id, SelectedProfile.Name + " Copy", cancellationToken);
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task DeleteSelectedProfileAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        if (SelectedProfile is null) return;
        await _profiles.DeleteProfileAsync(SelectedProfile.Id, SelectedProfile.Revision, cancellationToken);
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task SetDefaultProfileAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        if (SelectedProfile is null) return;
        await _profiles.SetDefaultProfileAsync(SelectedProfile.Id, SelectedProfile.Revision, cancellationToken);
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task ExportProfilesAsync(string path, CancellationToken cancellationToken = default) { using var operation = await EnterOperationAsync(cancellationToken); await File.WriteAllTextAsync(path, await _profiles.ExportProfilesAsync(cancellationToken), cancellationToken); }
    public async Task ImportProfilesAsync(string path, bool asCopy, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        await using var file = File.OpenRead(path);
        using var reader = new StreamReader(file);
        var json = await reader.ReadToEndAsync(cancellationToken);
        await _profiles.ImportProfilesAsync(json, new AiProfileImportOptions { ImportAsCopy = asCopy }, cancellationToken);
    }

    public void MarkSettingsDirty() => SettingsDirty = true;
    public void SaveSettings()
    {
        if (!Uri.TryCreate(SettingsEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttp || !endpoint.IsLoopback) throw new ArgumentException("Endpoint must be a loopback HTTP URL.");
        var settings = new StandaloneSettings { Endpoint = endpoint.ToString().TrimEnd('/'), DefaultModel = Required(SettingsModel, "Default model"), InferenceTimeoutSeconds = Positive(SettingsInferenceDeadline, "Inference deadline"), HealthTimeoutSeconds = Positive(SettingsHealthDeadline, "Health deadline"), Options = new ChatRequestOptions { Temperature = Double(SettingsTemperature, "Temperature"), ContextWindow = Positive(SettingsContext, "Context window"), MaxOutputTokens = Positive(SettingsMaxOutput, "Maximum output tokens"), KeepAlive = TimeSpan.FromMinutes(Positive(SettingsKeepAlive, "Keep-alive")) } };
        settings.Save(); SettingsDirty = false;
    }

    public void PrepareNewProfile(bool synthetic = false)
    {
        SelectedProfile = null;
        ProfileName = synthetic ? "Synthetic Inspection" : string.Empty;
        ProfileDescription = synthetic ? "Optional synthetic profile for manual inspection testing." : string.Empty;
        ProfileInstruction = synthetic ? "Answer concise synthetic inspection requests with Observations, Result, and Recommendation. Do not claim production qualification." : string.Empty;
        ProfileModel = string.Empty; Temperature = string.Empty; ContextWindow = string.Empty; MaxOutputTokens = string.Empty; KeepAliveMinutes = string.Empty;
    }
    private ChatRequestOptions ParseOptions() => new() { Temperature = OptionalDouble(Temperature, "Temperature"), ContextWindow = OptionalPositive(ContextWindow, "Context window"), MaxOutputTokens = OptionalPositive(MaxOutputTokens, "Maximum output tokens"), KeepAlive = OptionalKeepAlive(KeepAliveMinutes, "Keep-alive") };
    private static string Required(string value, string label) => string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{label} is required.") : value.Trim();
    private static string? BlankToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static int Positive(string value, string label) => int.TryParse(value, out var result) && result > 0 ? result : throw new ArgumentException($"{label} must be a positive integer.");
    private static double Double(string value, string label) => double.TryParse(value, out var result) && double.IsFinite(result) && result >= 0 && result <= 2 ? result : throw new ArgumentException($"{label} must be a finite number from 0 to 2.");
    private static double? OptionalDouble(string value, string label) => string.IsNullOrWhiteSpace(value) ? null : Double(value, label);
    private static int? OptionalPositive(string value, string label) => string.IsNullOrWhiteSpace(value) ? null : Positive(value, label);
    private static TimeSpan? OptionalKeepAlive(string value, string label) => string.IsNullOrWhiteSpace(value) ? null : TimeSpan.FromMinutes(Positive(value, label));
    private void LoadProfile(AiProfile? profile) { if (profile is null) return; ProfileName = profile.Name; ProfileDescription = profile.Description ?? string.Empty; ProfileInstruction = profile.SystemInstruction ?? string.Empty; ProfileModel = profile.Model ?? string.Empty; Temperature = profile.Options.Temperature?.ToString() ?? string.Empty; ContextWindow = profile.Options.ContextWindow?.ToString() ?? string.Empty; MaxOutputTokens = profile.Options.MaxOutputTokens?.ToString() ?? string.Empty; KeepAliveMinutes = profile.Options.KeepAlive is { } keepAlive ? ((int)keepAlive.TotalMinutes).ToString() : string.Empty; OnPropertyChanged(nameof(ProfileRevisionText)); }
    private void RefreshVisibleConversations() { VisibleConversations.Clear(); foreach (var item in Conversations.Where(c => string.IsNullOrWhiteSpace(SearchText) || c.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.UpdatedAtUtc)) VisibleConversations.Add(item); }
    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate) return new ValueTask(_shutdownTask ??= ShutdownAsync());
    }

    private async Task ShutdownAsync()
    {
        lock (_lifecycleGate) _disposed = true;
        if (_ownsCoordinator) _coordinator.CloseAdmission();
        await _coordinator.DrainAsync();
        if (_ownsCoordinator) _coordinator.Dispose();
        _coordinator.PropertyChanged -= CoordinatorPropertyChanged;
    }
    public async Task RefreshUnderLeaseAsync(OperationCoordinator.OperationLease operation, CancellationToken cancellationToken = default)
    {
        _coordinator.ValidateLease(operation);
        await RefreshCoreAsync(cancellationToken);
    }
    private void CoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e) => _uiContext.Post(_ =>
    {
        if (!_disposed) { OnPropertyChanged(nameof(IsBusy)); }
    }, null);
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; OnPropertyChanged(name); return true; }
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public event PropertyChangedEventHandler? PropertyChanged;
}
