using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ToDooo.Models;
using ToDooo.Helpers;

namespace ToDooo;

public sealed partial class MainWindow
{
    private void TodoTitle_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!HasMultiSelection &&
            sender is FrameworkElement { DataContext: TodoItem item } host &&
            FindTaggedChild<TextBlock>(host, "TaskTitleText") is { } title)
        {
            e.Handled = true;
            StartInlineTitleEdit(title, value => ViewModel.Rename(item, value));
        }
    }

    private void SubtaskTitle_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!HasMultiSelection &&
            sender is FrameworkElement { DataContext: SubtaskItem subtask } host &&
            FindTaggedChild<TextBlock>(host, "SubtaskTitleText") is { } title &&
            FindOwnerTodo(title) is { } owner)
        {
            e.Handled = true;
            StartInlineTitleEdit(title, value => ViewModel.RenameSubtask(owner, subtask, value));
        }
    }

    private void StartInlineTitleEdit(TextBlock title, Action<string> save)
    {
        InlineTitleEditor.Start(title, save);
        DispatcherQueue.TryEnqueue(FlushDeferredAppleReload);
    }
}
