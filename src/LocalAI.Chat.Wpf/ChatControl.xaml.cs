using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows;
using System.Windows.Threading;
using LocalAI.Core.Models;

namespace LocalAI.Chat.Wpf;

public partial class ChatControl : UserControl
{
    private ChatViewModel? _observedViewModel;
    private bool _followLatest = true;
    private bool _programmaticScroll;
    private bool _scrollQueued;
    private readonly HashSet<ChatMessageItem> _observedMessages = [];

    public ChatControl()
    {
        InitializeComponent();
        AddHandler(TextBox.KeyDownEvent, new KeyEventHandler(OnTextBoxKeyDown));
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }
    public ChatControl(ChatViewModel viewModel) : this() => DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

    private void OnTextBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBox { AcceptsReturn: true } || e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift) return;
        if (DataContext is ChatViewModel viewModel && viewModel.SendCommand.CanExecute(null))
        {
            e.Handled = true;
            viewModel.SendCommand.Execute(null);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as ChatViewModel);
        QueueScrollToLatest(force: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachViewModel();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded) AttachViewModel(e.NewValue as ChatViewModel);
    }

    private void AttachViewModel(ChatViewModel? viewModel)
    {
        if (ReferenceEquals(_observedViewModel, viewModel)) return;
        DetachViewModel();
        _observedViewModel = viewModel;
        if (viewModel is null) return;
        viewModel.Messages.CollectionChanged += MessagesChanged;
        foreach (var message in viewModel.Messages) ObserveMessage(message);
        QueueScrollToLatest(force: true);
    }

    private void DetachViewModel()
    {
        if (_observedViewModel is null) return;
        _observedViewModel.Messages.CollectionChanged -= MessagesChanged;
        foreach (var message in _observedMessages) message.PropertyChanged -= MessageChanged;
        _observedMessages.Clear();
        _observedViewModel = null;
    }

    private void MessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var message in _observedMessages) message.PropertyChanged -= MessageChanged;
            _observedMessages.Clear();
            foreach (var message in _observedViewModel?.Messages ?? []) ObserveMessage(message);
            QueueScrollToLatest(force: true);
            return;
        }

        if (e.NewItems is not null)
        {
            foreach (ChatMessageItem message in e.NewItems)
            {
                ObserveMessage(message);
                if (message.IsUser) QueueScrollToLatest(force: true);
            }
        }
        if (e.OldItems is not null)
            foreach (ChatMessageItem message in e.OldItems) UnobserveMessage(message);
        if (e.NewItems is not null && e.NewItems.Count > 0) QueueScrollToLatest(force: false);
    }

    private void ObserveMessage(ChatMessageItem message)
    {
        if (_observedMessages.Add(message)) message.PropertyChanged += MessageChanged;
    }

    private void UnobserveMessage(ChatMessageItem message)
    {
        if (_observedMessages.Remove(message)) message.PropertyChanged -= MessageChanged;
    }

    private void MessageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatMessageItem.Content) or nameof(ChatMessageItem.StatusText))
            QueueScrollToLatest(force: false);
    }

    private void HistoryScrollerChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_programmaticScroll) return;
        if (e.VerticalChange < -0.5)
        {
            _followLatest = false;
            return;
        }
        if (IsAtBottom()) _followLatest = true;
    }

    private bool IsAtBottom() => HistoryScroller.VerticalOffset >= HistoryScroller.ScrollableHeight - 8;

    private void QueueScrollToLatest(bool force)
    {
        if (force) _followLatest = true;
        if (!_followLatest || _scrollQueued) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _scrollQueued = false;
            if (!_followLatest || !IsLoaded) return;
            _programmaticScroll = true;
            try { HistoryScroller.ScrollToEnd(); }
            finally { _programmaticScroll = false; }
        }));
    }

    private void ShowMessageActions(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.ContextMenu!.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
    }

    private void CopyMessageFromMenu(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu menu }
            && menu.PlacementTarget is FrameworkElement { DataContext: ChatMessageItem message })
        {
            Clipboard.SetText(message.Content);
        }
    }

    private void CopyMessage(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatMessageItem message })
        {
            Clipboard.SetText(message.Content);
        }
    }

    private void NewConversation(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatViewModel viewModel || !viewModel.NewConversationCommand.CanExecute(null)) return;
        if (MessageBox.Show("Start a new conversation? The current conversation remains saved, but this view will switch to a new one.", "New conversation", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            viewModel.NewConversationCommand.Execute(null);
        }
    }

    private async void ProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || DataContext is not ChatViewModel viewModel || viewModel.IsInitializing || viewModel.IsSynchronizingProfiles || e.AddedItems[0] is not LocalAI.Core.Profiles.AiProfile profile || Equals(viewModel.SelectedProfile, profile)) return;
        try
        {
            await viewModel.SelectProfileAsync(profile);
        }
        catch (Exception ex)
        {
            viewModel.ShowError($"Profile could not be applied: {ex.Message}");
        }
    }
}
