using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Models;
using LocalAI.Core.Conversation;
using LocalAI.Core.Persistence;
using LocalAI.Core.Profiles;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.Standalone;

public partial class MainWindow : Window
{
    private readonly OllamaChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly StandaloneSettings _settings;
    private readonly OperationCoordinator _coordinator;
    private readonly StandaloneViewModel _management;
    private ChatViewModel? _chat;
    private bool _closeCompleted;
    private Task? _shutdownTask;
    private bool _switching;
    private bool _suppressSelection;

    public MainWindow()
    {
        InitializeComponent();
        try { _settings = StandaloneSettings.Load(); }
        catch (Exception ex) { _settings = new StandaloneSettings(); _startupWarning = ex.Message; }
        var options = new OllamaOptions
        {
            Endpoint = new Uri(_settings.Endpoint), DefaultModel = _settings.DefaultModel,
            InferenceTimeout = TimeSpan.FromSeconds(_settings.InferenceTimeoutSeconds), HealthTimeout = TimeSpan.FromSeconds(_settings.HealthTimeoutSeconds),
            Defaults = new OllamaOptions.ChatRequestDefaults { Temperature = _settings.Options.Temperature, ContextWindow = _settings.Options.ContextWindow, MaxOutputTokens = _settings.Options.MaxOutputTokens, KeepAlive = _settings.Options.KeepAlive }
        };
        _provider = new OllamaChatProvider(options);
        _store = new SqliteConversationStore();
        _coordinator = new OperationCoordinator();
        _management = new StandaloneViewModel(_store, _store, _settings, CreateChatAsync, DisposeChatAsync, CreateConversationAsync, _coordinator);
        DataContext = _management;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private string? _startupWarning;

    private async Task<Guid> CreateConversationAsync(AiProfile? profile, CancellationToken cancellationToken)
    {
        var selected = profile ?? await _store.GetDefaultProfileAsync(cancellationToken);
        using var conversation = await ChatConversation.CreateFromProfileAsync(
            _provider, _store, _store, selected.Id,
            providerDefaults: new ProfileResolutionDefaults { Model = _settings.DefaultModel, Options = _settings.Options },
            cancellationToken: cancellationToken);
        return conversation.ConversationId!.Value;
    }

    private async Task<ChatViewModel> CreateChatAsync(Guid? id, OperationCoordinator.OperationLease operation)
    {
        var chat = new ChatViewModel(_provider, _store, _store, new ProfileResolutionDefaults { Model = _settings.DefaultModel, Options = _settings.Options }, _coordinator,
            NewConversationFromChatAsync, ProfileSelectionFromChatAsync, RefreshAfterChatTurnAsync);
        try { await chat.InitializeAsync(id, operation.Token, operation); return chat; }
        catch { await chat.DisposeUnderLeaseAsync(operation); throw; }
    }

    private static async Task DisposeChatAsync(ChatViewModel chat, OperationCoordinator.OperationLease operation) => await chat.DisposeUnderLeaseAsync(operation);

    private void PublishChat(ChatViewModel chat)
    {
        if (_closeCompleted || _coordinator.IsAdmissionClosed) throw new InvalidOperationException("The host is shutting down.");
        _chat = chat;
        Chat.DataContext = chat;
    }

    private async Task NewConversationFromChatAsync(CancellationToken cancellationToken)
    {
        var previous = _chat;
        _switching = true;
        try { await _management.CreateNewAndReplaceAsync(previous, _management.SelectedProfile, PublishChat, cancellationToken: cancellationToken); }
        finally { _switching = false; }
    }

    private async Task ProfileSelectionFromChatAsync(AiProfile profile, CancellationToken cancellationToken)
    {
        var previous = _chat;
        var oldProfile = _management.SelectedProfile;
        _switching = true;
        try { await _management.CreateNewAndReplaceAsync(previous, profile, PublishChat, cancellationToken); }
        catch { _management.SelectedProfile = oldProfile; throw; }
        finally { _switching = false; }
    }

    private Task RefreshAfterChatTurnAsync(CancellationToken cancellationToken) => _management.RefreshAsync(cancellationToken);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { _suppressSelection = true; await _management.InitializeAsync(); var current = _management.Conversations.FirstOrDefault(); if (current is null) await _management.CreateNewAndReplaceAsync(null, publish: PublishChat); else await _management.OpenAndReplaceAsync(current.Id, null, PublishChat); if (_startupWarning is not null) ShowError(new InvalidDataException(_startupWarning)); }
        catch (Exception ex) { ShowError(ex); }
        finally { _suppressSelection = false; }
    }

    private async void ConversationSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var previousActiveId = _chat?.ConversationId;
        if (_suppressSelection || e.AddedItems.Count == 0 || e.AddedItems[0] is not ConversationSummary summary) return;
        if (_switching || _management.IsRefreshing || _management.IsShuttingDown)
        {
            RestoreActiveSelection(previousActiveId);
            return;
        }
        if (_chat?.IsGenerating == true)
        {
            RestoreActiveSelection(previousActiveId);
            MessageBox.Show(this, "Cancel or complete the active response before switching conversations.", "Generation active", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { _switching = true; var previous = _chat; await _management.OpenAndReplaceAsync(summary.Id, previous, PublishChat); }
        catch (Exception ex)
        {
            RestoreActiveSelection(previousActiveId);
            ShowError(ex);
        }
        finally { _switching = false; }
    }

    private void RestoreActiveSelection(Guid? activeId)
    {
        try
        {
            _suppressSelection = true;
            _management.SelectedConversation = activeId is Guid id
                ? _management.Conversations.FirstOrDefault(item => item.Id == id)
                : null;
        }
        finally { _suppressSelection = false; }
    }

    private async void NewConversation(object sender, RoutedEventArgs e)
    {
        if (_chat?.IsGenerating == true) { MessageBox.Show(this, "Cancel or complete the active response first."); return; }
        try { _switching = true; var previous = _chat; await _management.CreateNewAndReplaceAsync(previous, _management.SelectedProfile, PublishChat); } catch (Exception ex) { ShowError(ex); } finally { _switching = false; }
    }

    private async void RenameConversation(object sender, RoutedEventArgs e) { var id = _management.SelectedConversation?.Id; if (id is null) return; try { await _management.RenameAsync(id.Value, TitleBox.Text); } catch (Exception ex) { ShowError(ex); } }

    private async void DeleteConversation(object sender, RoutedEventArgs e)
    {
        var targetId = _management.SelectedConversation?.Id;
        if (targetId is null || MessageBox.Show(this, "Delete this saved conversation permanently?", "Confirm deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (_chat?.IsGenerating == true) { MessageBox.Show(this, "Cancel or complete the active response first."); return; }
        var previous = _chat;
        try { await _management.DeleteAndReplaceAsync(targetId.Value, previous, PublishChat); }
        catch (StandaloneViewModel.DeletionCommittedException ex)
        {
            RestoreActiveSelection(null);
            _chat = null;
            Chat.DataContext = null;
            if (previous is not null) { try { await previous.DisposeAsync(); } catch { } }
            ShowError(ex);
        }
        catch (Exception ex) { _chat = previous; Chat.DataContext = previous; RestoreActiveSelection(previous?.ConversationId); ShowError(ex); }
    }

    private void NewProfile(object sender, RoutedEventArgs e) { _management.PrepareNewProfile(); }
    private void SyntheticProfile(object sender, RoutedEventArgs e) { _management.PrepareNewProfile(true); }
    private async void SaveProfile(object sender, RoutedEventArgs e) { try { await _management.SaveProfileAsync(); await RefreshChatProfilesAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void DuplicateProfile(object sender, RoutedEventArgs e) { try { await _management.DuplicateSelectedProfileAsync(); await RefreshChatProfilesAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void DeleteProfile(object sender, RoutedEventArgs e) { if (MessageBox.Show(this, "Delete this profile? Existing conversations keep their snapshots.", "Confirm deletion", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return; try { await _management.DeleteSelectedProfileAsync(); await RefreshChatProfilesAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void SetDefaultProfile(object sender, RoutedEventArgs e) { try { await _management.SetDefaultProfileAsync(); await RefreshChatProfilesAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void ImportProfiles(object sender, RoutedEventArgs e) { var dialog = new OpenFileDialog { Filter = "Profile JSON (*.json)|*.json|All files (*.*)|*.*" }; if (dialog.ShowDialog(this) != true) return; try { await _management.ImportProfilesAsync(dialog.FileName, true); await _management.RefreshAsync(); await RefreshChatProfilesAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void ExportProfiles(object sender, RoutedEventArgs e) { var dialog = new SaveFileDialog { Filter = "Profile JSON (*.json)|*.json", FileName = "localai-profiles.json" }; if (dialog.ShowDialog(this) != true) return; try { await _management.ExportProfilesAsync(dialog.FileName); } catch (Exception ex) { ShowError(ex); } }
    private void SaveSettings(object sender, RoutedEventArgs e) { try { _management.SaveSettings(); MessageBox.Show(this, "Settings saved. Restart the application to apply provider changes to new conversations.", "Settings saved", MessageBoxButton.OK, MessageBoxImage.Information); } catch (Exception ex) { ShowError(ex); } }
    private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, "LocalAI Toolkit", MessageBoxButton.OK, MessageBoxImage.Error);
    private Task RefreshChatProfilesAsync() => _chat?.RefreshProfilesAsync() ?? Task.CompletedTask;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closeCompleted) return;
        e.Cancel = true;
        if (_shutdownTask is null) _shutdownTask = ShutdownAsync();
        try { await _shutdownTask; } catch (Exception ex) { ShowError(ex); }
    }

    private async Task ShutdownAsync()
    {
        _coordinator.CloseAdmission();
        await _coordinator.DrainAsync();
        if (_chat is not null) await _chat.DisposeAsync();
        await _management.DisposeAsync();
        _store.Dispose();
        _provider.Dispose();
        _coordinator.Dispose();
        _closeCompleted = true;
        await Dispatcher.InvokeAsync(Close);
    }
}
