using System.Windows;

using LocalAI.Chat.Wpf;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.SampleHost;

public partial class MainWindow : Window
{
    private readonly OllamaChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly ChatViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        var options = OllamaOptions.Default with { Defaults = OllamaOptions.Default.Defaults with { MaxOutputTokens = 2048 } };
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
        Loaded += async (_, _) => await _viewModel.InitializeAsync();
        Closed += async (_, _) => { await _viewModel.DisposeAsync(); _store.Dispose(); _provider.Dispose(); };
    }
}
