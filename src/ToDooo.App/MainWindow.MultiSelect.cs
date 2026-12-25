using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ToDooo.Helpers;
using ToDooo.Models;
using Windows.System;
using Windows.UI.Core;

namespace ToDooo;

/// <summary>
/// 待办多选批量操作：Ctrl 点击多选、Shift 点击连选，底部浮出批量操作栏
/// （批量完成 / 顺延明天 / 批量删除）。
/// </summary>
public sealed partial class MainWindow
{
    private readonly HashSet<long> _selectedTodoIds = [];
    private long? _lastSelectedTodoId;
    private bool _selectionRefreshQueued;

    private bool HasMultiSelection => _selectedTodoIds.Count > 0;

    private void TodoCard_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { DataContext: TodoItem item } card)
        {
            return;
        }

        if (!WindowDragHelper.IsPrimaryPointerPressed(card, e))
        {
            return;
        }

        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(CoreVirtualKeyStates.Down);

        if (!ctrl && !shift && !HasMultiSelection)
        {
            return;
        }

        e.Handled = true;

        if (shift && _lastSelectedTodoId is long anchorId)
        {
            var items = ViewModel.Items;
            var a = -1;
            var b = -1;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].Id == anchorId) a = i;
                if (items[i].Id == item.Id) b = i;
            }

            if (a >= 0 && b >= 0)
            {
                var start = Math.Min(a, b);
                var end = Math.Max(a, b);
                for (var i = start; i <= end; i++)
                {
                    if (items[i].ShowListCard)
                    {
                        _selectedTodoIds.Add(items[i].Id);
                    }
                }
            }
            else
            {
                _selectedTodoIds.Add(item.Id);
            }
        }
        else
        {
            if (!_selectedTodoIds.Remove(item.Id))
            {
                _selectedTodoIds.Add(item.Id);
            }

            _lastSelectedTodoId = item.Id;
        }

        UpdateMultiSelectionVisuals();
    }

    private void ReconcileSelection()
    {
        _selectionRefreshQueued = false;
        if (!HasMultiSelection)
        {
            return;
        }

        _selectedTodoIds.IntersectWith(ViewModel.Items.Select(item => item.Id));
        UpdateMultiSelectionVisuals();
    }

    private void UpdateMultiSelectionVisuals()
    {
        foreach (var item in ViewModel.AllItems)
        {
            item.IsSelected = _selectedTodoIds.Contains(item.Id);
        }

        if (_selectedTodoIds.Count > 0)
        {
            BatchCountText.Text = $"已选 {_selectedTodoIds.Count} 项";
            if (BatchBar.Visibility != Visibility.Visible)
            {
                BatchBar.Visibility = Visibility.Visible;
                Motion.Enter(BatchBar, vertical: 6);
            }
        }
        else
        {
            BatchBar.Visibility = Visibility.Collapsed;
            _lastSelectedTodoId = null;
        }
    }

    private void ClearMultiSelection()
    {
        if (_selectedTodoIds.Count == 0)
        {
            return;
        }

        _selectedTodoIds.Clear();
        UpdateMultiSelectionVisuals();
    }

    private List<TodoItem> GetSelectedTodos()
        => ViewModel.Items.Where(t => _selectedTodoIds.Contains(t.Id)).ToList();

    private void BatchComplete_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in GetSelectedTodos())
        {
            if (!item.IsDone)
            {
                ViewModel.SetDone(item, true);
            }
        }

        ClearMultiSelection();
        UpdateFilterVisuals();
    }

    private void BatchTomorrow_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in GetSelectedTodos())
        {
            ViewModel.ScheduleAt(item, DateTime.Today.AddDays(1) + DefaultScheduleTime(item.DueAt));
        }

        ClearMultiSelection();
        UpdateFilterVisuals();
    }

    private async void BatchDelete_Click(object sender, RoutedEventArgs e)
    {
        var targets = GetSelectedTodos();
        if (targets.Count == 0)
        {
            return;
        }

        var confirm = _settings.Current.ConfirmBeforeDelete;
        if (confirm)
        {
            var dialog = CreateCardDialog("删除待办", $"确定删除选中的 {targets.Count} 条待办吗？", "删除");
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        ClearMultiSelection();
        foreach (var item in targets)
        {
            ViewModel.Delete(item);
        }

        UpdateFilterVisuals();
        if (!confirm)
        {
            ShowUndo($"已删除 {targets.Count} 条待办", targets);
        }
    }

    private void CancelSelection_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (HasMultiSelection)
        {
            args.Handled = true;
            ClearMultiSelection();
        }
    }

    private void BatchClear_Click(object sender, RoutedEventArgs e) => ClearMultiSelection();
}
