using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Models;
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
    private readonly StandaloneViewModel _management;
    private ChatViewModel? _chat;
    private bool _closeCompleted;
    private bool _switching;

    public MainWindow()
    {
        InitializeComponent();
        _settings = StandaloneSettings.Load();
        var options = new OllamaOptions
        {
            Endpoint = new Uri(_settings.Endpoint), DefaultModel = _settings.DefaultModel,
            InferenceTimeout = TimeSpan.FromSeconds(_settings.InferenceTimeoutSeconds), HealthTimeout = TimeSpan.FromSeconds(_settings.HealthTimeoutSeconds),
            Defaults = new OllamaOptions.ChatRequestDefaults { Temperature = _settings.Options.Temperature, ContextWindow = _settings.Options.ContextWindow, MaxOutputTokens = _settings.Options.MaxOutputTokens, KeepAlive = _settings.Options.KeepAlive }
        };
        _provider = new OllamaChatProvider(options);
        _store = new SqliteConversationStore();
        _management = new StandaloneViewModel(_store, _store, _settings, CreateChatAsync, DisposeChatAsync);
        DataContext = _management;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async Task<ChatViewModel> CreateChatAsync(Guid? id)
    {
        var chat = new ChatViewModel(_provider, _store, _store, new ProfileResolutionDefaults { Model = _settings.DefaultModel, Options = _settings.Options });
        try { await chat.InitializeAsync(id); return chat; }
        catch { await chat.DisposeAsync(); throw; }
    }

    private static async Task DisposeChatAsync(ChatViewModel chat) => await chat.DisposeAsync();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { await _management.InitializeAsync(); var current = _management.Conversations.FirstOrDefault(); _chat = current is null ? await _management.CreateNewAsync() : await _management.OpenAsync(current.Id); Chat.DataContext = _chat; }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void ConversationSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_switching || e.AddedItems.Count == 0 || e.AddedItems[0] is not ConversationSummary summary) return;
        if (_chat?.IsGenerating == true) { MessageBox.Show(this, "Cancel or complete the active response before switching conversations.", "Generation active", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        try { _switching = true; var replacement = await _management.OpenAsync(summary.Id); var previous = _chat; _chat = replacement; Chat.DataContext = replacement; if (previous is not null) await previous.DisposeAsync(); }
        catch (Exception ex) { ShowError(ex); }
        finally { _switching = false; }
    }

    private async void NewConversation(object sender, RoutedEventArgs e)
    {
        if (_chat?.IsGenerating == true) { MessageBox.Show(this, "Cancel or complete the active response first."); return; }
        try { var replacement = await _management.CreateNewAsync(); var previous = _chat; _chat = replacement; Chat.DataContext = replacement; if (previous is not null) await previous.DisposeAsync(); } catch (Exception ex) { ShowError(ex); }
    }

    private async void RenameConversation(object sender, RoutedEventArgs e) { try { await _management.RenameSelectedAsync(TitleBox.Text); } catch (Exception ex) { ShowError(ex); } }

    private async void DeleteConversation(object sender, RoutedEventArgs e)
    {
        if (_management.SelectedConversation is null || MessageBox.Show(this, "Delete this saved conversation permanently?", "Confirm deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { if (_chat is not null) await _chat.DisposeAsync(); await _management.DeleteSelectedAsync(); var next = _management.Conversations.FirstOrDefault(); _chat = next is null ? await _management.CreateNewAsync() : await _management.OpenAsync(next.Id); Chat.DataContext = _chat; } catch (Exception ex) { ShowError(ex); }
    }

    private void NewProfile(object sender, RoutedEventArgs e) { _management.PrepareNewProfile(); }
    private void SyntheticProfile(object sender, RoutedEventArgs e) { _management.PrepareNewProfile(true); }
    private async void SaveProfile(object sender, RoutedEventArgs e) { try { await _management.SaveProfileAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void DuplicateProfile(object sender, RoutedEventArgs e) { try { await _management.DuplicateSelectedProfileAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void DeleteProfile(object sender, RoutedEventArgs e) { if (MessageBox.Show(this, "Delete this profile? Existing conversations keep their snapshots.", "Confirm deletion", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return; try { await _management.DeleteSelectedProfileAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void SetDefaultProfile(object sender, RoutedEventArgs e) { try { await _management.SetDefaultProfileAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void ImportProfiles(object sender, RoutedEventArgs e) { var dialog = new OpenFileDialog { Filter = "Profile JSON (*.json)|*.json|All files (*.*)|*.*" }; if (dialog.ShowDialog(this) != true) return; try { await _management.ImportProfilesAsync(dialog.FileName, true); await _management.RefreshAsync(); } catch (Exception ex) { ShowError(ex); } }
    private async void ExportProfiles(object sender, RoutedEventArgs e) { var dialog = new SaveFileDialog { Filter = "Profile JSON (*.json)|*.json", FileName = "localai-profiles.json" }; if (dialog.ShowDialog(this) != true) return; try { await _management.ExportProfilesAsync(dialog.FileName); } catch (Exception ex) { ShowError(ex); } }
    private void SaveSettings(object sender, RoutedEventArgs e) { try { _management.SaveSettings(); MessageBox.Show(this, "Settings saved. Restart the application to apply provider changes to new conversations.", "Settings saved", MessageBoxButton.OK, MessageBoxImage.Information); } catch (Exception ex) { ShowError(ex); } }
    private void ShowError(Exception ex) => MessageBox.Show(this, ex.Message, "LocalAI Toolkit", MessageBoxButton.OK, MessageBoxImage.Error);

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closeCompleted) return; e.Cancel = true;
        try { if (_chat is not null) await _chat.DisposeAsync(); await _management.DisposeAsync(); _store.Dispose(); _provider.Dispose(); _closeCompleted = true; Close(); } catch (Exception ex) { ShowError(ex); }
    }
}
