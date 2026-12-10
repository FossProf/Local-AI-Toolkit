using System.Windows;

using System.ComponentModel;
using LocalAI.Chat.Wpf;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.SampleHost;

public partial class MainWindow : Window
{
    private readonly OllamaChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly OperationCoordinator _coordinator;
    private readonly ChatViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        var options = OllamaOptions.Default;
        _provider = new OllamaChatProvider(options);
        _store = new SqliteConversationStore();
        _coordinator = new OperationCoordinator();
        _viewModel = new ChatViewModel(_provider, _store, _store, new LocalAI.Core.Profiles.ProfileResolutionDefaults
        {
            Model = options.DefaultModel,
            Options = new LocalAI.Core.Models.ChatRequestOptions
            {
                Temperature = options.Defaults.Temperature,
                ContextWindow = options.Defaults.ContextWindow,
                MaxOutputTokens = options.Defaults.MaxOutputTokens,
                KeepAlive = options.Defaults.KeepAlive
            }
        }, _coordinator);
        Chat.DataContext = _viewModel;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.InitializeAsync(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "LocalAI initialization failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private bool _closeCompleted;
    private Task? _shutdownTask;

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closeCompleted) return;
        e.Cancel = true;
        try
        {
            _shutdownTask ??= ShutdownAsync();
            await _shutdownTask;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "LocalAI shutdown failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task ShutdownAsync()
    {
        _coordinator.CloseAdmission();
        await _coordinator.DrainAsync();
        await _viewModel.DisposeAsync();
        _store.Dispose();
        _provider.Dispose();
        _coordinator.Dispose();
        await Dispatcher.InvokeAsync(() => { _closeCompleted = true; Close(); });
    }
}
