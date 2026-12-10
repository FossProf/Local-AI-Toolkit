using System.Windows;

using System.ComponentModel;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Context;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.SampleHost;

public partial class MainWindow : Window
{
    private readonly OllamaChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly OperationCoordinator _coordinator;
    private readonly ChatViewModel _viewModel;
    private static readonly Guid DemoContextId = Guid.Parse("6d1e0c4d-3f21-4c7c-8e2e-9c6f6f9f0009");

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
        try
        {
            await _viewModel.InitializeAsync();
            await SetDemoContextAsync("HOST_ALPHA");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "LocalAI initialization failed", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void SetAlpha(object sender, RoutedEventArgs e) => await SetDemoContextAsync("HOST_ALPHA");
    private async void SetBeta(object sender, RoutedEventArgs e) => await SetDemoContextAsync("HOST_BETA");

    private async Task SetDemoContextAsync(string marker)
    {
        try
        {
            await _viewModel.ReplaceContextAsync([
                new HostContextItem { Id = DemoContextId, Source = "SampleHost synthetic demo", Content = $"Project marker: {marker}", Scope = HostContextScope.Conversation }
            ]);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Context update failed", MessageBoxButton.OK, MessageBoxImage.Error); }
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
