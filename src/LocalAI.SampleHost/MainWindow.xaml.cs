using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using LocalAI.Core.Context;
using LocalAI.Chat.Wpf;
using LocalAI.Core.Models;
using LocalAI.Core.Profiles;
using LocalAI.Providers.Ollama;
using LocalAI.Storage;

namespace LocalAI.SampleHost;

public partial class MainWindow : Window
{
    private readonly OllamaChatProvider _provider;
    private readonly SqliteConversationStore _store;
    private readonly OperationCoordinator _coordinator;
    private readonly ChatViewModel _viewModel;
    private readonly SyntheticInspectionWorkflow _workflow;
    private SyntheticInspectionProject? _activeProject;
    private bool _suppressProjectSelection;
    private bool _initialized;
    private bool _closeCompleted;
    private Task? _shutdownTask;

    public MainWindow()
    {
        InitializeComponent();
        var options = OllamaOptions.Default;
        _provider = new OllamaChatProvider(options);
        var sampleDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LocalAI Toolkit",
            "SampleHost");
        Directory.CreateDirectory(sampleDataDirectory);
        _store = new SqliteConversationStore(Path.Combine(sampleDataDirectory, "conversations.db"));
        _coordinator = new OperationCoordinator();
        var defaults = new ProfileResolutionDefaults
        {
            Model = options.DefaultModel,
            Options = new ChatRequestOptions
            {
                Temperature = options.Defaults.Temperature,
                ContextWindow = options.Defaults.ContextWindow,
                MaxOutputTokens = options.Defaults.MaxOutputTokens,
                KeepAlive = options.Defaults.KeepAlive
            }
        };
        _workflow = new SyntheticInspectionWorkflow(
            _provider,
            _store,
            _coordinator,
            defaults,
            Path.Combine(sampleDataDirectory, "identity.json"));
        _viewModel = new ChatViewModel(
            _provider,
            _store,
            _store,
            defaults,
            _coordinator,
            hostBeforeSend: RefreshActiveProjectContextAsync);
        Chat.DataContext = _viewModel;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _workflow.InitializeAsync();
            ProjectSelector.ItemsSource = _workflow.Projects;
            _initialized = true;
            await SwitchProjectAsync(_workflow.Projects[0]);
        }
        catch (Exception ex) { ShowError(ex, "LocalAI integration initialization failed"); }
    }

    private async void ProjectChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!_initialized || _suppressProjectSelection || ProjectSelector.SelectedItem is not SyntheticInspectionProject project) return;
        try { await SwitchProjectAsync(project); }
        catch (Exception ex)
        {
            RestoreProjectSelection();
            ShowError(ex, "Project navigation failed");
        }
    }

    private async Task SwitchProjectAsync(SyntheticInspectionProject project)
    {
        if (project.ConversationId is not Guid conversationId) throw new InvalidOperationException("The project conversation is unavailable.");
        if (_viewModel.IsGenerating || _workflow.IsReviewing) throw new InvalidOperationException("Finish or cancel the active operation before switching projects.");
        _workflow.ValidateProjectContext(project);
        var context = _workflow.ContextFor(project);
        using var lease = await _coordinator.EnterAsync();
        await _viewModel.InitializeAsync(conversationId, lease.Token, lease);
        await _viewModel.ReplaceContextAsync(context, lease);
        _activeProject = project;
        await Dispatcher.InvokeAsync(() =>
        {
            _suppressProjectSelection = true;
            ProjectSelector.SelectedItem = project;
            Observations.Text = project.Observations;
            ProjectStatus.Text = $"Active: {project.Name}  ({project.Marker})";
            ReviewOutput.Text = project.AcceptedReview is null ? "No accepted review." : FormatReview(project.AcceptedReview);
            _suppressProjectSelection = false;
        });
    }

    private async void RefreshContext(object sender, RoutedEventArgs e)
    {
        try { if (_activeProject is not null) await _viewModel.ReplaceContextAsync(_workflow.ContextFor(_activeProject)); }
        catch (Exception ex) { ShowError(ex, "Context refresh failed"); }
    }

    private void ObservationsChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_activeProject is not null && !_suppressProjectSelection)
        {
            _activeProject.Observations = Observations.Text;
            ReviewOutput.Text = "Pending review invalidated by source observation change.";
        }
    }

    private async void RunReview(object sender, RoutedEventArgs e)
    {
        if (_activeProject is null) return;
        ReviewButton.IsEnabled = false;
        CancelReviewButton.IsEnabled = true;
        AcceptReviewButton.IsEnabled = false;
        RejectReviewButton.IsEnabled = false;
        ReviewOutput.Text = "Review in progress...";
        ProjectSelector.IsEnabled = false;
        try
        {
            var result = await _workflow.ReviewAsync(_activeProject);
            var proposal = _activeProject.PendingReview;
            ReviewOutput.Text = result.IsStructuredSuccess && proposal is not null
                ? FormatReview(proposal.Review)
                : $"Review not published as application data.\nInference: {result.InferenceOutcome}\nValidation: {result.ValidationOutcome}\n{_workflow.LastReviewPublication?.Message ?? result.ErrorMessage}";
        }
        catch (Exception ex) { ShowError(ex, "Structured review failed"); }
        finally
        {
            ReviewButton.IsEnabled = true;
            CancelReviewButton.IsEnabled = false;
            RefreshReviewControls();
            ProjectSelector.IsEnabled = true;
        }
    }

    private void CancelReview(object sender, RoutedEventArgs e)
    {
        try { _workflow.CancelReview(); }
        catch (Exception ex) { ShowError(ex, "Review cancellation failed"); }
    }

    private void AcceptReview(object sender, RoutedEventArgs e)
    {
        if (_activeProject?.PendingReview is null) return;
        try
        {
            _workflow.Accept(_activeProject);
            ReviewOutput.Text = _activeProject.AcceptedReview is { } accepted ? FormatReview(accepted) : "Review accepted.";
            RefreshReviewControls();
        }
        catch (Exception ex) { ShowError(ex, "Review acceptance failed"); RefreshReviewControls(); }
    }

    private void RejectReview(object sender, RoutedEventArgs e)
    {
        if (_activeProject is null) return;
        try
        {
            _workflow.Reject(_activeProject);
            ReviewOutput.Text = "Review rejected; source observations were preserved.";
        }
        catch (Exception ex) { ShowError(ex, "Review rejection failed"); }
        finally { RefreshReviewControls(); }
    }

    private void RefreshReviewControls()
    {
        var hasProposal = _activeProject?.PendingReview is not null;
        AcceptReviewButton.IsEnabled = hasProposal && !_workflow.IsReviewing;
        RejectReviewButton.IsEnabled = hasProposal && !_workflow.IsReviewing;
        CancelReviewButton.IsEnabled = _workflow.IsReviewing;
    }

    private Task RefreshActiveProjectContextAsync(OperationCoordinator.OperationLease operation)
    {
        if (_activeProject is null) return Task.CompletedTask;
        _workflow.EnsureConversationIdentity(_activeProject, _viewModel.ConversationId);
        var context = _workflow.ContextFor(_activeProject);
        _ = new HostContextSnapshot(context, new ContextBudget());
        return _viewModel.ReplaceContextAsync(context, operation);
    }

    private void RestoreProjectSelection()
    {
        _suppressProjectSelection = true;
        ProjectSelector.SelectedItem = _activeProject;
        _suppressProjectSelection = false;
    }

    private static string FormatReview(InspectionReview review) => JsonSerializer.Serialize(review, new JsonSerializerOptions { WriteIndented = true });
    private void ShowError(Exception ex, string title) => MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closeCompleted) return;
        e.Cancel = true;
        try { _shutdownTask ??= ShutdownAsync(); await _shutdownTask; }
        catch (Exception ex) { ShowError(ex, "LocalAI shutdown failed"); }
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
