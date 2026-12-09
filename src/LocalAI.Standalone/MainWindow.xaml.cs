using System.Windows;

using System.ComponentModel;
using LocalAI.Chat.Wpf;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.Standalone;

public partial class MainWindow : Window
{
    private readonly OllamaChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly ChatViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        var options = new OllamaOptions
        {
            Endpoint = new Uri("http://127.0.0.1:11434"), DefaultModel = "qwen2.5:7b", MaxConcurrency = 1,
            InferenceTimeout = OllamaOptions.DefaultInferenceTimeout, HealthTimeout = OllamaOptions.DefaultHealthTimeout,
            Defaults = new OllamaOptions.ChatRequestDefaults { Temperature = 0.1, ContextWindow = 4096, MaxOutputTokens = 2048, KeepAlive = TimeSpan.FromMinutes(15) }
        };
        _provider = new OllamaChatProvider(options);
        _store = new SqliteConversationStore();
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
        });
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

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closeCompleted) return;
        e.Cancel = true;
        try
        {
            await _viewModel.DisposeAsync();
            _store.Dispose();
            _provider.Dispose();
            _ = Dispatcher.BeginInvoke(new Action(() => { _closeCompleted = true; Close(); }));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "LocalAI shutdown failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
