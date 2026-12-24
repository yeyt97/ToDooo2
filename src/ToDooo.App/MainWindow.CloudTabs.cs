using System.Numerics;
using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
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
    private int _tabTransitionVersion;
    private bool _tabTransitionRunning;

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

    private void ApplyTodoListLayout()
    {
        if (ViewModel.TabbedListMode)
        {
            return;
        }

        CommitListAddDraft();
        CommitTabAddDraft();
        if (AddBar.Visibility == Visibility.Visible)
        {
            CommitAddDraft();
            CloseAddBar();
        }
        ViewModel.SetTabbedListMode(true);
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
        var oldId = ViewModel.SelectedCloudListId;
        var oldIndex = ViewModel.CloudTabs.ToList().FindIndex(item => item.Id == oldId);
        var newIndex = ViewModel.CloudTabs.ToList().FindIndex(item => item.Id == tab.Id);
        var direction = newIndex >= oldIndex ? 1 : -1;

        FinishTabComposerBeforeTabChange();

        _tabTransitionVersion++;
        var version = _tabTransitionVersion;

        // 标签高亮立刻跟上点击，内容再交给合成线程做过渡，点击不会有「没反应」的迟滞感。
        ViewModel.SelectCloudList(tab.Id, applyFilter: false);

        var host = TodoContentHost;
        ElementCompositionPreview.SetIsTranslationEnabled(host, true);
        var visual = ElementCompositionPreview.GetElementVisual(host);
        var compositor = visual.Compositor;

        // 连续快速切换时先停掉上一段动画并归位，再从可见状态重新开始。
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        visual.Opacity = 1f;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);

        var outEase = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.32f, 0f),
            new Vector2(0.67f, 0f));

        var outSlide = compositor.CreateVector3KeyFrameAnimation();
        outSlide.Duration = TimeSpan.FromMilliseconds(90);
        outSlide.InsertKeyFrame(0f, Vector3.Zero);
        outSlide.InsertKeyFrame(1f, new Vector3(-10f * direction, 0f, 0f), outEase);

        var outFade = compositor.CreateScalarKeyFrameAnimation();
        outFade.Duration = TimeSpan.FromMilliseconds(80);
        outFade.InsertKeyFrame(0f, 1f);
        outFade.InsertKeyFrame(1f, 0f, outEase);

        _tabTransitionRunning = true;

        var outBatch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        outBatch.Completed += (_, _) => _dispatcher.TryEnqueue(() =>
        {
            if (version != _tabTransitionVersion)
            {
                return;
            }

            // 先换数据，再把入场动画交给合成线程。这里不再同步 UpdateLayout：
            // 容器创建和布局那点时间动画照常在走，就不会「先卡一下再淡入」。
            ViewModel.RefreshVisibleItems();
            UpdateSmartViewVisuals();

            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 0f;
            visual.Properties.InsertVector3("Translation", new Vector3(16f * direction, 0f, 0f));

            var inEase = compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.16f, 1f),
                new Vector2(0.3f, 1f));

            var inSlide = compositor.CreateVector3KeyFrameAnimation();
            inSlide.Duration = TimeSpan.FromMilliseconds(240);
            inSlide.InsertKeyFrame(0f, new Vector3(16f * direction, 0f, 0f));
            inSlide.InsertKeyFrame(1f, Vector3.Zero, inEase);

            var inFade = compositor.CreateScalarKeyFrameAnimation();
            inFade.Duration = TimeSpan.FromMilliseconds(200);
            inFade.InsertKeyFrame(0f, 0f);
            inFade.InsertKeyFrame(1f, 1f, inEase);

            var inBatch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            inBatch.Completed += (_, _) => _dispatcher.TryEnqueue(() =>
            {
                if (version != _tabTransitionVersion)
                {
                    return;
                }

                visual.StopAnimation("Opacity");
                visual.StopAnimation("Translation");
                visual.Opacity = 1f;
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                _tabTransitionRunning = false;
                FlushDeferredAppleReload();
            });

            visual.StartAnimation("Opacity", inFade);
            visual.StartAnimation("Translation", inSlide);
            inBatch.End();
        });

        visual.StartAnimation("Opacity", outFade);
        visual.StartAnimation("Translation", outSlide);
        outBatch.End();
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

    private void CloudTabAddButton_Click(object sender, RoutedEventArgs e)
    {
        StartTabComposer();
    }

    private void CloudTabAdd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string listId } || listId.Length == 0)
        {
            return;
        }

        FinishTabComposerBeforeTabChange();
        ViewModel.SelectCloudList(listId);
        StartTabComposer();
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
