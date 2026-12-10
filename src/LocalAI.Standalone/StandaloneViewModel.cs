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
    private readonly Func<Guid?, Task<ChatViewModel>> _createChat;
    private readonly Func<ChatViewModel, Task> _disposeChat;
    private readonly SemaphoreSlim _operations = new(1, 1);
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

    public StandaloneViewModel(IConversationStore store, IAiProfileStore profiles, StandaloneSettings settings,
        Func<Guid?, Task<ChatViewModel>> createChat, Func<ChatViewModel, Task> disposeChat)
    {
        _store = store;
        _profiles = profiles;
        _createChat = createChat;
        _disposeChat = disposeChat;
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
        var conversations = await _store.ListConversationsAsync(cancellationToken);
        var profiles = await _profiles.ListProfilesAsync(cancellationToken);
        Conversations.Clear(); foreach (var item in conversations) Conversations.Add(item);
        Profiles.Clear(); foreach (var item in profiles) Profiles.Add(item);
        RefreshVisibleConversations();
        if (SelectedProfile is null) SelectedProfile = Profiles.FirstOrDefault(p => p.IsDefault) ?? Profiles.FirstOrDefault();
        if (SelectedConversation is not null) SelectedConversation = Conversations.FirstOrDefault(c => c.Id == SelectedConversation.Id);
    }

    private async Task<OperationLease> EnterOperationAsync(CancellationToken cancellationToken)
    {
        lock (_lifecycleGate) if (_disposed) throw new ObjectDisposedException(nameof(StandaloneViewModel));
        await _operations.WaitAsync(cancellationToken);
        lock (_lifecycleGate) if (_disposed) { _operations.Release(); throw new ObjectDisposedException(nameof(StandaloneViewModel)); }
        return new OperationLease(_operations);
    }

    private sealed class OperationLease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    /* The following methods are serialized by the UI's shared operation gate through their callers. */
    private async Task RefreshAfterMutationAsync(CancellationToken cancellationToken) => await RefreshCoreAsync(cancellationToken);

    public async Task<ChatViewModel> OpenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        var summary = Conversations.FirstOrDefault(c => c.Id == id) ?? throw new InvalidOperationException("Conversation was not found.");
        SelectedConversation = summary;
        return await _createChat(id);
    }

    public async Task<ChatViewModel> CreateNewAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        var created = await _store.CreateConversationAsync(new CreateConversationRequest { Title = "New conversation" }, cancellationToken);
        await RefreshAfterMutationAsync(cancellationToken);
        SelectedConversation = Conversations.First(c => c.Id == created.Id);
        return await _createChat(created.Id);
    }

    public async Task RenameSelectedAsync(string title, CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        if (SelectedConversation is null) return;
        await _store.RenameConversationAsync(SelectedConversation.Id, title, cancellationToken);
        await RefreshAfterMutationAsync(cancellationToken);
    }

    public async Task DeleteSelectedAsync(CancellationToken cancellationToken = default)
    {
        using var operation = await EnterOperationAsync(cancellationToken);
        if (SelectedConversation is null) return;
        var id = SelectedConversation.Id;
        await _store.DeleteConversationAsync(id, cancellationToken);
        SelectedConversation = null;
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
        ProfileModel = string.Empty; Temperature = "0.1"; ContextWindow = "4096"; MaxOutputTokens = "2048"; KeepAliveMinutes = "15";
    }
    private ChatRequestOptions ParseOptions() => new() { Temperature = Double(Temperature, "Temperature"), ContextWindow = Positive(ContextWindow, "Context window"), MaxOutputTokens = Positive(MaxOutputTokens, "Maximum output tokens"), KeepAlive = TimeSpan.FromMinutes(Positive(KeepAliveMinutes, "Keep-alive")) };
    private static string Required(string value, string label) => string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{label} is required.") : value.Trim();
    private static string? BlankToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static int Positive(string value, string label) => int.TryParse(value, out var result) && result > 0 ? result : throw new ArgumentException($"{label} must be a positive integer.");
    private static double Double(string value, string label) => double.TryParse(value, out var result) && double.IsFinite(result) && result >= 0 && result <= 2 ? result : throw new ArgumentException($"{label} must be a finite number from 0 to 2.");
    private void LoadProfile(AiProfile? profile) { if (profile is null) return; ProfileName = profile.Name; ProfileDescription = profile.Description ?? string.Empty; ProfileInstruction = profile.SystemInstruction ?? string.Empty; ProfileModel = profile.Model ?? string.Empty; Temperature = profile.Options.Temperature?.ToString() ?? "0.1"; ContextWindow = profile.Options.ContextWindow?.ToString() ?? "4096"; MaxOutputTokens = profile.Options.MaxOutputTokens?.ToString() ?? "2048"; KeepAliveMinutes = ((int)(profile.Options.KeepAlive?.TotalMinutes ?? 15)).ToString(); OnPropertyChanged(nameof(ProfileRevisionText)); }
    private void RefreshVisibleConversations() { VisibleConversations.Clear(); foreach (var item in Conversations.Where(c => string.IsNullOrWhiteSpace(SearchText) || c.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.UpdatedAtUtc)) VisibleConversations.Add(item); }
    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate) return new ValueTask(_shutdownTask ??= ShutdownAsync());
    }

    private async Task ShutdownAsync()
    {
        lock (_lifecycleGate) _disposed = true;
        await _operations.WaitAsync();
        _operations.Release();
        _operations.Dispose();
    }
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return false; field = value; OnPropertyChanged(name); return true; }
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public event PropertyChangedEventHandler? PropertyChanged;
}
