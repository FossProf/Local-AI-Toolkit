using System.Windows.Controls;
using System.Windows.Input;
using System.Windows;
using LocalAI.Core.Models;

namespace LocalAI.Chat.Wpf;

public partial class ChatControl : UserControl
{
    public ChatControl()
    {
        InitializeComponent();
        AddHandler(TextBox.KeyDownEvent, new KeyEventHandler(OnTextBoxKeyDown));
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
