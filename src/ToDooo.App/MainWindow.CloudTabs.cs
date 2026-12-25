using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ToDooo.Helpers;
using ToDooo.Models;
using ToDooo.Services.ICloud;
using Windows.ApplicationModel.DataTransfer;

namespace ToDooo;

public sealed partial class MainWindow
{
    private const string TabDragKey = "ToDooo.CloudTabDrag";
    private string? _pendingTabDropListId;
    private string? _draggingTabId;
    private string? _pendingTabReorderTargetId;
    private bool _pendingTabReorderAfter;
    private Border? _tabDropIndicator;
    private string _cloudTabsHiddenSignature = string.Empty;

    private void RefreshCloudTabs()
    {
        var lists = new List<CloudListTabInfo>();
        var rank = 0;
        foreach (var list in AppleRepository.Lists.OfType<JsonObject>())
        {
            if (list["is_group"]?.GetValue<bool>() == true)
            {
                continue;
            }

            var id = AppleTodoRepository.Text(list, "id");
            if (id.Length == 0)
            {
                continue;
            }

            var currentRank = rank++;
            if (ViewModel.HiddenCloudListIds.Contains(id, StringComparer.Ordinal))
            {
                continue;
            }

            var title = AppleTodoRepository.Text(list, "title");
            lists.Add(new CloudListTabInfo(
                id,
                title.Length == 0 ? "未命名列表" : title,
                AppleTodoRepository.Text(list, "color_hex"),
                currentRank));
        }

        ViewModel.ReplaceCloudTabs(lists, _settings.Current.TodoTabOrder);
        _cloudTabsHiddenSignature = string.Join("\u001f", ViewModel.HiddenCloudListIds);
    }

    private void RefreshCloudTabsIfHiddenChanged()
    {
        var signature = string.Join("\u001f", ViewModel.HiddenCloudListIds);
        if (signature != _cloudTabsHiddenSignature)
        {
            RefreshCloudTabs();
        }
    }

    private void CloudTabList_PointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        var properties = args.GetCurrentPoint(CloudTabList).Properties;
        if (properties.IsHorizontalMouseWheel || properties.MouseWheelDelta == 0 ||
            FindVisualChild<ScrollViewer>(CloudTabList) is not { ScrollableWidth: > 0 } scroll)
        {
            return;
        }

        var offset = Math.Clamp(scroll.HorizontalOffset - properties.MouseWheelDelta * 0.75, 0, scroll.ScrollableWidth);
        scroll.ChangeView(offset, null, null, disableAnimation: true);
        args.Handled = true;
    }

    private void CloudTabList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CloudListTab tab)
        {
            if (tab.Id == ViewModel.SelectedCloudListId)
            {
                return;
            }

            SelectCloudTabWithTransition(tab);
        }
    }

    private void SelectCloudTabWithTransition(CloudListTab tab)
    {
        var current = ViewModel.CloudTabs.FirstOrDefault(candidate => candidate.IsSelected);
        var direction = current is null || ViewModel.CloudTabs.IndexOf(tab) > ViewModel.CloudTabs.IndexOf(current) ? 1 : -1;
        CommitTabAddDraft();
        ClearMultiSelection();
        ViewModel.SelectCloudList(tab.Id);
        UpdateTodoReorderAvailability();
        UpdateListActions();
        CloudTabList.ScrollIntoView(tab);
        Motion.Enter(TodoContentHost, horizontal: 8 * direction);
    }

    private void AllListsButton_Click(object sender, RoutedEventArgs args)
    {
        if (ViewModel.IsAllListsSelected)
        {
            return;
        }

        CommitTabAddDraft();
        ClearMultiSelection();
        ViewModel.SelectAllCloudLists();
        UpdateTodoReorderAvailability();
        UpdateListActions();
        Motion.Enter(TodoContentHost, horizontal: -8);
    }

    private void CloudTabItem_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;
    }

    private void CloudTabList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        _pendingTabDropListId = null;
        ClearTabDropIndicator();
        _pendingTabReorderTargetId = null;
        _pendingTabReorderAfter = false;
        _draggingTabId = (e.Items.FirstOrDefault() as CloudListTab)?.Id;
        if (_draggingTabId is { Length: > 0 } tabId)
        {
            e.Data.Properties[TabDragKey] = true;
            e.Data.RequestedOperation = DataPackageOperation.Move;
            e.Data.SetData("ToDooo.CloudTab", tabId);
        }
    }

    private void CloudTabList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        ClearTabDropIndicator();
        _pendingTabReorderTargetId = null;
        _pendingTabReorderAfter = false;
        _draggingTabId = null;
        _settings.Current.TodoTabOrder = ViewModel.CloudTabs.Select(tab => tab.Id).ToList();
        _settings.Save();
    }

    private void CloudTabList_DragOver(object sender, DragEventArgs e)
    {
        if (_draggingTabId is not { Length: > 0 } draggedId ||
            _pendingReorderSnapshot is not null ||
            !e.DataView.Properties.ContainsKey(TabDragKey))
        {
            return;
        }

        if (!TryFindTabDropTarget(e.GetPosition(CloudTabList).X, out var targetId, out var after) ||
            targetId == draggedId)
        {
            ClearTabDropIndicator();
            _pendingTabReorderTargetId = null;
            _pendingTabReorderAfter = false;
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.IsCaptionVisible = false;
            e.DragUIOverride.IsGlyphVisible = false;
            e.Handled = true;
            return;
        }

        _pendingTabReorderTargetId = targetId;
        _pendingTabReorderAfter = after;
        ShowTabDropIndicator(targetId, after);
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private void CloudTabList_Drop(object sender, DragEventArgs e)
    {
        if (_draggingTabId is not { Length: > 0 } draggedId ||
            !e.DataView.Properties.ContainsKey(TabDragKey))
        {
            return;
        }

        var targetId = _pendingTabReorderTargetId;
        var after = _pendingTabReorderAfter;
        ClearTabDropIndicator();
        _pendingTabReorderTargetId = null;
        _pendingTabReorderAfter = false;
        _draggingTabId = null;
        if (targetId is not null &&
            targetId != draggedId &&
            ViewModel.MoveCloudTab(draggedId, targetId, after))
        {
            _settings.Current.TodoTabOrder = ViewModel.CloudTabs.Select(tab => tab.Id).ToList();
            _settings.Save();
        }

        e.Handled = true;
    }

    private bool TryFindTabDropTarget(double pointerX, out string targetId, out bool after)
    {
        CloudListTab? lastTab = null;
        foreach (var tab in ViewModel.CloudTabs)
        {
            if (CloudTabList.ContainerFromItem(tab) is not FrameworkElement container)
            {
                continue;
            }

            lastTab = tab;
            var origin = container.TransformToVisual(CloudTabList)
                .TransformPoint(new Windows.Foundation.Point(0, 0));
            if (pointerX < origin.X + container.ActualWidth / 2)
            {
                targetId = tab.Id;
                after = false;
                return true;
            }
        }

        targetId = lastTab?.Id ?? string.Empty;
        after = true;
        return targetId.Length > 0;
    }

    private void ShowTabDropIndicator(string targetId, bool after)
    {
        ClearTabDropIndicator();
        var tab = ViewModel.CloudTabs.FirstOrDefault(candidate => candidate.Id == targetId);
        if (tab is null ||
            CloudTabList.ContainerFromItem(tab) is not DependencyObject container)
        {
            return;
        }

        var indicator = FindTaggedChild<Border>(container, "TabDropIndicator");
        if (indicator is null)
        {
            return;
        }

        indicator.HorizontalAlignment = after ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        indicator.Visibility = Visibility.Visible;
        _tabDropIndicator = indicator;
    }

    private void ClearTabDropIndicator()
    {
        if (_tabDropIndicator is { } indicator)
        {
            indicator.Visibility = Visibility.Collapsed;
            _tabDropIndicator = null;
        }
    }

    private void CloudTabItem_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CloudListTab tab } ||
            _pendingReorderSnapshot is null || _pendingDragItemId is not long draggedId)
        {
            return;
        }

        var dragged = ViewModel.AllItems.FirstOrDefault(item => item.Id == draggedId);
        if (dragged is null || dragged.CloudListId == tab.Id)
        {
            _pendingTabDropListId = null;
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
            return;
        }

        _pendingTabDropListId = tab.Id;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"移到「{tab.Title}」";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
        e.Handled = true;
    }

    private void CloudTabItem_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CloudListTab tab } ||
            _pendingReorderSnapshot is null || _pendingDragItemId is not long draggedId)
        {
            return;
        }

        var dragged = ViewModel.AllItems.FirstOrDefault(item => item.Id == draggedId);
        if (dragged is null || dragged.CloudListId == tab.Id)
        {
            _pendingTabDropListId = null;
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
            return;
        }

        _pendingTabDropListId = tab.Id;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.Handled = true;
    }
}
