using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ToDooo.Helpers;
using ToDooo.Models;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace ToDooo;

public sealed partial class MainWindow
{
    private TodoItem? _listAddHost;
    private TextBox? _listAddBox;
    private TextBox? _tabAddBox;
    private enum TabComposerPhase
    {
        Closed,
        Opening,
        Editing,
        Collapsing,
        Syncing,
        Success,
        Closing,
    }

    private enum TabComposerMotion
    {
        None,
        Opening,
        Closing,
        Submitting,
    }

    private readonly Stopwatch _tabComposerClock = new();
    private double _tabComposerElapsedSeconds;
    private double _tabComposerLastFrameSeconds;
    private double _tabComposerDurationSeconds;
    private double _tabComposerFromWidth;
    private double _tabComposerToWidth;
    private double _tabComposerFromRadius;
    private double _tabComposerToRadius;
    private double _tabComposerFromButtonSize;
    private double _tabComposerToButtonSize;
    private double _tabComposerFromContentOpacity;
    private double _tabComposerFromPlusOpacity;
    private double _tabComposerFromCheckOpacity;
    private bool _tabComposerFocusRequested;
    private bool _tabComposerRenderHooked;
    private TabComposerPhase _tabComposerPhase = TabComposerPhase.Closed;
    private TabComposerMotion _tabComposerMotion = TabComposerMotion.None;
    private TodoItem? _tabAddPendingItem;
    private bool _tabAddSyncFinished;
    private bool _tabAddSyncFailed;
    private DateTime _tabAddSpinnerReadyAt;
    private int _tabAddSyncCheckVersion;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _tabAddSuccessTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _tabAddSyncTimeoutTimer;

    private void AppleListGroup_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement group)
        {
            SetListGroupAddHover(group, true);
        }
    }

    private void AppleListGroup_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement group)
        {
            SetListGroupAddHover(group, false);
        }
    }

    private static void SetListGroupAddHover(FrameworkElement group, bool hovered)
    {
        if (FindTaggedChild<Button>(group, "ListGroupAddButton") is not { } button)
        {
            return;
        }

        button.Opacity = hovered ? 1 : 0;
        button.IsHitTestVisible = hovered;
    }

    private void AppleListAddButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoItem header })
        {
            StartListAdd(header);
        }
    }

    private void AppleListGroupAdd_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string listId } || listId.Length == 0)
        {
            return;
        }

        var header = ViewModel.Items.FirstOrDefault(item => item.ShowListHeader && item.CloudListId == listId)
            ?? ViewModel.Items.FirstOrDefault(item => item.CloudListId == listId);
        if (header is not null)
        {
            StartListAdd(header);
        }
    }

    private void StartListAdd(TodoItem header)
    {
        if (header.CloudListId.Length == 0)
        {
            return;
        }

        if (header.ListAddActive && ReferenceEquals(_listAddHost, header))
        {
            FocusListAddBox(header);
            return;
        }

        CommitListAddDraft();
        if (ViewModel.CollapsedCloudListIds.Contains(header.CloudListId))
        {
            ViewModel.ToggleCloudListCollapsed(header.CloudListId);
            _settings.Current.CollapsedTodoListIds = ViewModel.CollapsedCloudListIds.ToList();
            _settings.Save();
        }

        header.ListAddActive = true;
        _listAddHost = header;
        DispatcherQueue.TryEnqueue(() => FocusListAddBox(header));
    }

    private void FocusListAddBox(TodoItem header)
    {
        if (!header.ListAddActive)
        {
            if (ReferenceEquals(_listAddHost, header))
            {
                _listAddHost = null;
            }

            _listAddBox = null;
            return;
        }

        TextBox? box = null;
        if (ViewModel.Items.Contains(header) &&
            TodoList.ContainerFromItem(header) is DependencyObject container)
        {
            box = FindTaggedChild<TextBox>(container, "ListGroupAddBox");
        }

        _listAddBox = box;
        box?.Focus(FocusState.Programmatic);
    }

    private void ListGroupAddBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            _listAddBox = box;
            if (box.DataContext is TodoItem header)
            {
                _listAddHost = header;
            }

            AttachComposerMenu(box);
        }
    }

    private void ListGroupAddBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            if (_textComposing)
            {
                return;
            }

            e.Handled = true;
            CommitListAdd(box, keepOpen: false);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            box.Text = string.Empty;
            if (box.DataContext is TodoItem header)
            {
                CloseListAddComposer(header);
            }
        }
    }

    private void ListGroupAddBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        ScheduleComposerFocusCheck(
            () => IsWithinOrSelf(FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject, box),
            () => CommitListAdd(box, keepOpen: false),
            () =>
            {
                if (box.IsLoaded && box.DataContext is TodoItem { ListAddActive: true } header)
                {
                    FocusListAddBox(header);
                }
            });
    }

    private void ListGroupAddCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TodoItem header })
        {
            return;
        }

        if (ViewModel.Items.Contains(header) &&
            TodoList.ContainerFromItem(header) is DependencyObject container &&
            FindTaggedChild<TextBox>(container, "ListGroupAddBox") is { } box)
        {
            CommitListAdd(box, keepOpen: false);
        }
    }

    private void CommitListAddDraft()
    {
        if (_listAddHost is not { } header)
        {
            return;
        }

        if (_listAddBox is { } box && box.IsLoaded && ReferenceEquals(box.DataContext, header))
        {
            CommitListAdd(box, keepOpen: false);
        }
        else
        {
            CloseListAddComposer(header);
        }
    }

    private void CommitListAddForList(string listId)
    {
        if (_listAddHost is not { } header || header.CloudListId != listId)
        {
            return;
        }

        if (_listAddBox is { } box && box.IsLoaded && ReferenceEquals(box.DataContext, header))
        {
            CommitListAdd(box, keepOpen: false);
        }
        else
        {
            CloseListAddComposer(header);
        }
    }

    private void CommitListAdd(TextBox box, bool keepOpen)
    {
        if (!box.IsLoaded || box.DataContext is not TodoItem header || !header.ListAddActive)
        {
            if (ReferenceEquals(_listAddBox, box) &&
                (!box.IsLoaded || box.DataContext is not TodoItem { ListAddActive: true }))
            {
                _listAddBox = null;
            }

            return;
        }

        var title = box.Text.Trim();
        if (title.Length > 0 && header.CloudListId.Length > 0)
        {
            var parsed = NaturalDateParser.ParseRich(title, DateTime.Now);
            ViewModel.AddItem(new TodoItem
            {
                Title = parsed.Title,
                DueAt = parsed.DueAt,
                Recurrence = parsed.Recurrence,
                IsImportant = parsed.IsImportant,
                CloudListId = header.CloudListId,
                CloudListTitle = header.CloudListTitle,
                CloudListColor = header.CloudListColor,
                CloudListRank = header.CloudListRank,
            });
            box.Text = string.Empty;
            UpdateFilterVisuals();
        }

        if (keepOpen && header.ListAddActive && header.ShowListHeader)
        {
            _listAddBox = null;
            DispatcherQueue.TryEnqueue(() => FocusListAddBox(header));
            return;
        }

        CloseListAddComposer(header);
    }

    private void CloseListAddComposer(TodoItem header)
    {
        header.ListAddActive = false;
        if (ReferenceEquals(_listAddHost, header))
        {
            _listAddHost = null;
        }

        if (_listAddBox is { } box && ReferenceEquals(box.DataContext, header))
        {
            _listAddBox = null;
        }
    }

    private void StartTabComposer()
    {
        if (!ViewModel.TabbedListMode)
        {
            return;
        }

        if (ViewModel.SelectedCloudListId.Length == 0)
        {
            if (ViewModel.CloudTabs.FirstOrDefault() is not { } first)
            {
                return;
            }

            ViewModel.SelectCloudList(first.Id);
        }

        if (_tabComposerPhase is TabComposerPhase.Collapsing or
            TabComposerPhase.Syncing or TabComposerPhase.Success)
        {
            return;
        }

        if (_tabComposerPhase == TabComposerPhase.Editing)
        {
            FocusTabAddBox();
            return;
        }

        ViewModel.TabComposerActive = true;
        _tabComposerPhase = TabComposerPhase.Opening;
        AnimateTabComposer(TabComposerMotion.Opening);
        TabAddCard.UpdateLayout();
    }

    private void FocusTabAddBox()
    {
        if (!ViewModel.TabComposerActive || _tabComposerPhase != TabComposerPhase.Editing)
        {
            _tabAddBox = null;
            return;
        }

        _tabAddBox = TabAddBox;
        if (!TabAddBox.IsLoaded)
        {
            _tabAddBox = null;
            return;
        }

        TabAddBox.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ViewModel.TabComposerActive &&
                _tabComposerPhase == TabComposerPhase.Editing &&
                TabAddBox.IsLoaded)
            {
                TabAddBox.Focus(FocusState.Programmatic);
            }
        });
    }

    private void TabAddBox_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box)
        {
            _tabAddBox = box;
            AttachComposerMenu(box);
        }
    }

    private void TabAddBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            if (_textComposing)
            {
                return;
            }

            e.Handled = true;
            CommitTabAdd(box, keepOpen: false);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            box.Text = string.Empty;
            CloseTabComposer();
        }
    }

    private void TabAddBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        ScheduleComposerFocusCheck(
            () => IsWithinOrSelf(FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject, box),
            () => CommitTabAdd(box, keepOpen: false),
            () =>
            {
                if (ViewModel.TabComposerActive &&
                    _tabComposerPhase == TabComposerPhase.Editing &&
                    box.IsLoaded)
                {
                    FocusTabAddBox();
                }
            });
    }

    private void TabAddCheck_Click(object sender, RoutedEventArgs e)
    {
        CommitTabAdd(TabAddBox, keepOpen: false);
    }

    private void CommitTabAddDraft()
    {
        if (_tabComposerPhase != TabComposerPhase.Editing)
        {
            return;
        }

        CommitTabAdd(TabAddBox, keepOpen: false);
    }

    private void CommitTabAdd(TextBox box, bool keepOpen)
    {
        if (!ViewModel.TabComposerActive || _tabComposerPhase != TabComposerPhase.Editing)
        {
            return;
        }

        var listId = ViewModel.SelectedCloudListId;
        var tab = ViewModel.CloudTabs.FirstOrDefault(candidate => candidate.Id == listId);
        var title = box.Text.Trim();
        if (title.Length == 0 || tab is null)
        {
            CloseTabComposer();
            return;
        }

        var parsed = NaturalDateParser.ParseRich(title, DateTime.Now);
        var item = new TodoItem
        {
            Title = parsed.Title,
            DueAt = parsed.DueAt,
            Recurrence = parsed.Recurrence,
            IsImportant = parsed.IsImportant,
            CloudListId = tab.Id,
            CloudListTitle = tab.Title,
            CloudListColor = tab.Color,
            CloudListRank = tab.Rank,
        };
        box.Text = string.Empty;

        if (keepOpen)
        {
            ViewModel.AddItem(item);
            UpdateFilterVisuals();
            _tabAddBox = TabAddBox;
            DispatcherQueue.TryEnqueue(FocusTabAddBox);
            return;
        }

        if (!ViewModel.QueueAddItem(item))
        {
            CloseTabComposer();
            return;
        }

        BeginTabAddSubmission(item);
    }

    private void BeginTabAddSubmission(TodoItem item)
    {
        CancelTabAddSuccessTimer();
        CancelTabAddSyncTimeout();
        StopTabAddSpinner();
        _tabAddPendingItem = item;
        _tabAddSyncFinished = false;
        _tabAddSyncFailed = false;
        _tabAddSyncCheckVersion++;
        TabAddSyncGlyph.Opacity = 0;
        TabAddPlus.Opacity = 0;
        TabAddBox.IsReadOnly = true;
        TabAddContent.IsHitTestVisible = false;
        TabAddSaveButton.IsHitTestVisible = false;
        _tabComposerPhase = TabComposerPhase.Collapsing;
        AnimateTabComposer(TabComposerMotion.Submitting);
    }

    private void CloseTabComposer()
    {
        if (_tabComposerPhase is TabComposerPhase.Closed or TabComposerPhase.Closing)
        {
            return;
        }

        if (_tabComposerPhase is TabComposerPhase.Collapsing or
            TabComposerPhase.Syncing or TabComposerPhase.Success)
        {
            FinishTabComposerImmediately();
            return;
        }

        CancelTabAddSuccessTimer();
        CancelTabAddSyncTimeout();
        StopTabAddSpinner();
        _tabAddBox = null;
        if (TabAddBox.Text.Length > 0)
        {
            TabAddBox.Text = string.Empty;
        }

        _tabComposerPhase = TabComposerPhase.Closing;
        AnimateTabComposer(TabComposerMotion.Closing);
    }

    private void FinishTabComposerImmediately()
    {
        CommitPendingTabAddItem();
        CancelTabAddSuccessTimer();
        CancelTabAddSyncTimeout();
        StopTabAddSpinner();
        CancelTabAddSuccessBurst();
        StopTabComposerMotion();

        _tabComposerPhase = TabComposerPhase.Closed;
        _tabComposerMotion = TabComposerMotion.None;
        if (ViewModel.TabComposerActive)
        {
            ViewModel.TabComposerActive = false;
        }

        _tabAddBox = null;
        if (TabAddBox.Text.Length > 0)
        {
            TabAddBox.Text = string.Empty;
        }

        HideTabComposerCard();
        DispatcherQueue.TryEnqueue(FlushDeferredAppleReload);
    }

    private void FinishTabComposerBeforeTabChange()
    {
        if (_tabComposerPhase == TabComposerPhase.Editing)
        {
            CommitTabAdd(TabAddBox, keepOpen: false);
        }

        FinishTabComposerImmediately();
    }

    private void StopTabComposerMotion()
    {
        if (_tabComposerRenderHooked)
        {
            _tabComposerRenderHooked = false;
            CompositionTarget.Rendering -= TabComposer_Rendering;
        }
        _tabComposerClock.Stop();
    }

    private void HideTabComposerCard()
    {
        TabAddCard.Visibility = Visibility.Collapsed;
        TabAddCard.Width = 42;
        TabAddCard.CornerRadius = new CornerRadius(21);
        TabAddCard.Background = new SolidColorBrush(TabComposerBaseColor());
        TabAddContent.Opacity = 0;
        TabAddContent.IsHitTestVisible = false;
        TabAddPlus.Opacity = 1;
        TabAddCheckGlyph.Opacity = 0;
        TabAddSyncGlyph.Opacity = 0;
        TabAddBox.IsReadOnly = false;
        TabAddSaveButton.Width = 34;
        TabAddSaveButton.Height = 34;
        TabAddSaveButton.Margin = new Thickness(0, 0, 4, 0);
        TabAddSaveButton.IsHitTestVisible = true;
    }

    private async void CompletePendingTabAddFromSync(bool success)
    {
        var pendingItem = _tabAddPendingItem;
        if (pendingItem is null ||
            _tabComposerPhase is not (TabComposerPhase.Collapsing or TabComposerPhase.Syncing))
        {
            return;
        }

        var checkVersion = ++_tabAddSyncCheckVersion;
        _tabAddSyncFinished = true;
        _tabAddSyncFailed = !success;
        if (success)
        {
            try
            {
                var status = await AppleRepository.Service.CallAsync("sync_status");
                var pendingPushes = status?["pending_pushes"]?.GetValue<int>() ?? 0;
                if (pendingPushes > 0)
                {
                    if (checkVersion == _tabAddSyncCheckVersion &&
                        ReferenceEquals(_tabAddPendingItem, pendingItem))
                    {
                        _tabAddSyncFinished = false;
                    }

                    return;
                }
            }
            catch
            {
                // 状态读取失败时沿用同步事件，避免按钮一直停在转圈状态。
            }
        }

        if (checkVersion != _tabAddSyncCheckVersion ||
            !ReferenceEquals(_tabAddPendingItem, pendingItem) ||
            _tabComposerPhase is not (TabComposerPhase.Collapsing or TabComposerPhase.Syncing))
        {
            return;
        }

        if (_tabComposerPhase == TabComposerPhase.Syncing)
        {
            ScheduleTabAddSuccessIfReady();
        }
    }

    private void ScheduleTabAddSuccessIfReady()
    {
        if (_tabComposerPhase != TabComposerPhase.Syncing ||
            !_tabAddSyncFinished ||
            _tabAddSuccessTimer is not null)
        {
            return;
        }

        var remaining = _tabAddSpinnerReadyAt - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            BeginTabAddSuccess();
            return;
        }

        var timer = _dispatcher.CreateTimer();
        _tabAddSuccessTimer = timer;
        timer.Interval = remaining;
        timer.IsRepeating = false;
        timer.Tick += (sender, _) =>
        {
            sender.Stop();
            if (ReferenceEquals(_tabAddSuccessTimer, sender))
            {
                _tabAddSuccessTimer = null;
            }

            BeginTabAddSuccess();
        };
        timer.Start();
    }

    private void BeginTabAddSuccess()
    {
        CancelTabAddSuccessTimer();
        CancelTabAddSyncTimeout();
        if (_tabComposerPhase != TabComposerPhase.Syncing || _tabAddPendingItem is null)
        {
            return;
        }

        StopTabAddSpinner();
        if (_tabAddSyncFailed)
        {
            CommitPendingTabAddItem();
            CloseTabComposerAfterFailure();
            return;
        }

        _tabComposerPhase = TabComposerPhase.Success;
        CommitPendingTabAddItem();
        PlayTabAddSuccessBurst(TabComposerBaseColor(), FinishTabAddSuccess);
    }

    private void CloseTabComposerAfterFailure()
    {
        TabAddCheckGlyph.Opacity = 0;
        TabAddSyncGlyph.Opacity = 0;
        TabAddPlus.Opacity = 0;
        _tabComposerPhase = TabComposerPhase.Closing;
        AnimateTabComposer(TabComposerMotion.Closing);
    }

    private void CommitPendingTabAddItem()
    {
        var item = _tabAddPendingItem;
        _tabAddPendingItem = null;
        if (item is null)
        {
            return;
        }

        ViewModel.CommitQueuedItem(item);
        UpdateFilterVisuals();
    }

    private void FinishTabAddSuccess()
    {
        _tabComposerPhase = TabComposerPhase.Closed;
        _tabComposerMotion = TabComposerMotion.None;
        _tabAddBox = null;
        if (ViewModel.TabComposerActive)
        {
            ViewModel.TabComposerActive = false;
        }

        HideTabComposerCard();
        DispatcherQueue.TryEnqueue(FlushDeferredAppleReload);
    }

    private void CancelTabAddSuccessTimer()
    {
        _tabAddSuccessTimer?.Stop();
        _tabAddSuccessTimer = null;
    }

    private void StartTabAddSyncTimeout()
    {
        CancelTabAddSyncTimeout();
        var timer = _dispatcher.CreateTimer();
        _tabAddSyncTimeoutTimer = timer;
        timer.Interval = TimeSpan.FromSeconds(60);
        timer.IsRepeating = false;
        timer.Tick += (sender, _) =>
        {
            sender.Stop();
            if (ReferenceEquals(_tabAddSyncTimeoutTimer, sender))
            {
                _tabAddSyncTimeoutTimer = null;
            }

            if (_tabComposerPhase == TabComposerPhase.Syncing && !_tabAddSyncFinished)
            {
                CompletePendingTabAddFromSync(success: false);
            }
        };
        timer.Start();
    }

    private void CancelTabAddSyncTimeout()
    {
        _tabAddSyncTimeoutTimer?.Stop();
        _tabAddSyncTimeoutTimer = null;
    }

    private void AnimateTabComposer(TabComposerMotion motion)
    {
        var open = motion == TabComposerMotion.Opening;
        var wasVisible = TabAddCard.Visibility == Visibility.Visible;
        if ((motion is TabComposerMotion.Closing or TabComposerMotion.Submitting) && !wasVisible)
        {
            return;
        }

        var baseColor = TabComposerBaseColor();
        var startWidth = wasVisible ? TabAddCard.Width : 42;
        var startRadius = wasVisible ? TabAddCard.CornerRadius.TopLeft : 21;
        var startContentOpacity = wasVisible ? TabAddContent.Opacity : 0;
        var startPlusOpacity = wasVisible ? TabAddPlus.Opacity : 1;
        var startCheckOpacity = wasVisible ? TabAddCheckGlyph.Opacity : 0;
        if (double.IsNaN(startWidth) || startWidth <= 0)
        {
            startWidth = 42;
        }
        if (double.IsNaN(startRadius))
        {
            startRadius = 21;
        }

        TabAddCard.Visibility = Visibility.Visible;
        TabAddBox.IsReadOnly = !open;
        TabAddContent.IsHitTestVisible = open;
        TabAddSaveButton.IsHitTestVisible = open;
        if (motion == TabComposerMotion.Submitting)
        {
            TabAddSyncGlyph.Opacity = 0;
            TabAddPlus.Opacity = 0;
        }

        var surfaceColor = TabComposerSurfaceColor(baseColor);
        TabAddCard.Background = new AcrylicBrush
        {
            TintColor = surfaceColor,
            TintOpacity = TabComposerExpandedTintOpacity(),
            FallbackColor = surfaceColor,
        };

        _tabComposerMotion = motion;
        _tabComposerFromWidth = Math.Max(42, startWidth);
        _tabComposerToWidth = open ? TabComposerExpandedWidth() : 42;
        _tabComposerFromRadius = Math.Clamp(startRadius, 14, 21);
        _tabComposerToRadius = 21;
        var startButtonSize = wasVisible && !double.IsNaN(TabAddSaveButton.Width)
            ? TabAddSaveButton.Width
            : 42;
        _tabComposerFromButtonSize = Math.Clamp(startButtonSize, 34, 42);
        _tabComposerToButtonSize = open ? 34 : 42;
        _tabComposerFromContentOpacity = startContentOpacity;
        _tabComposerFromPlusOpacity = startPlusOpacity;
        _tabComposerFromCheckOpacity = startCheckOpacity;
        _tabComposerDurationSeconds = motion switch
        {
            TabComposerMotion.Opening => 0.30,
            TabComposerMotion.Submitting => 0.24,
            _ => 0.22,
        };
        _tabComposerFocusRequested = false;

        ApplyTabComposerFrame(0);

        _tabComposerElapsedSeconds = 0;
        _tabComposerLastFrameSeconds = 0;
        _tabComposerClock.Restart();
        if (!_tabComposerRenderHooked)
        {
            _tabComposerRenderHooked = true;
            CompositionTarget.Rendering += TabComposer_Rendering;
        }
    }

    private void TabComposer_Rendering(object? sender, object e)
    {
        var now = _tabComposerClock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _tabComposerLastFrameSeconds, 0.001, 0.05);
        _tabComposerLastFrameSeconds = now;
        _tabComposerElapsedSeconds += dt;
        var progress = Math.Clamp(_tabComposerElapsedSeconds / _tabComposerDurationSeconds, 0, 1);
        ApplyTabComposerFrame(progress);

        if (_tabComposerMotion == TabComposerMotion.Opening &&
            progress >= 0.86 &&
            !_tabComposerFocusRequested)
        {
            _tabComposerFocusRequested = true;
            FocusTabAddBox();
        }

        if (progress < 1)
        {
            return;
        }

        _tabComposerRenderHooked = false;
        CompositionTarget.Rendering -= TabComposer_Rendering;
        _tabComposerClock.Stop();

        var completedMotion = _tabComposerMotion;
        _tabComposerMotion = TabComposerMotion.None;
        if (completedMotion == TabComposerMotion.Opening)
        {
            _tabComposerPhase = TabComposerPhase.Editing;
            FocusTabAddBox();
        }
        else if (completedMotion == TabComposerMotion.Submitting)
        {
            _tabComposerPhase = TabComposerPhase.Syncing;
            TabAddCheckGlyph.Opacity = 0;
            TabAddSyncGlyph.Opacity = 0;
            TabAddPlus.Opacity = 0;
            _tabAddSpinnerReadyAt = DateTime.UtcNow.AddMilliseconds(420);
            StartTabAddSpinner();
            StartTabAddSyncTimeout();
            ScheduleTabAddSuccessIfReady();
        }
        else if (completedMotion == TabComposerMotion.Closing)
        {
            _tabComposerPhase = TabComposerPhase.Closed;
            _tabAddBox = null;
            if (ViewModel.TabComposerActive)
            {
                ViewModel.TabComposerActive = false;
            }

            HideTabComposerCard();
            DispatcherQueue.TryEnqueue(FlushDeferredAppleReload);
        }
    }

    private void ApplyTabComposerFrame(double progress)
    {
        var morph = EaseInOutCubic(progress);
        var width = Lerp(_tabComposerFromWidth, _tabComposerToWidth, morph);
        if (_tabComposerMotion == TabComposerMotion.Opening)
        {
            width += Math.Sin(morph * Math.PI) * 3;
        }
        TabAddCard.Width = width;

        var buttonSize = Lerp(
            _tabComposerFromButtonSize,
            _tabComposerToButtonSize,
            morph);
        TabAddSaveButton.Width = buttonSize;
        TabAddSaveButton.Height = buttonSize;
        TabAddSaveButton.Margin = new Thickness(
            0,
            0,
            (42 - buttonSize) / 2,
            0);

        var radius = Lerp(_tabComposerFromRadius, _tabComposerToRadius, morph);
        TabAddCard.CornerRadius = new CornerRadius(radius);

        if (_tabComposerMotion == TabComposerMotion.Opening)
        {
            var plusFade = EaseInOutCubic(Math.Clamp((progress - 0.18) / 0.27, 0, 1));
            var checkFade = EaseOutCubic(Math.Clamp((progress - 0.46) / 0.30, 0, 1));
            var contentFade = EaseInOutCubic(Math.Clamp((progress - 0.52) / 0.34, 0, 1));
            TabAddPlus.Opacity = Lerp(_tabComposerFromPlusOpacity, 0, plusFade);
            TabAddCheckGlyph.Opacity = Lerp(_tabComposerFromCheckOpacity, 1, checkFade);
            TabAddContent.Opacity = Lerp(_tabComposerFromContentOpacity, 1, contentFade);
        }
        else if (_tabComposerMotion == TabComposerMotion.Closing)
        {
            var contentFade = EaseInOutCubic(Math.Clamp(progress / 0.30, 0, 1));
            var plusFade = EaseOutCubic(Math.Clamp((progress - 0.52) / 0.33, 0, 1));
            TabAddContent.Opacity = Lerp(_tabComposerFromContentOpacity, 0, contentFade);
            TabAddCheckGlyph.Opacity = Lerp(_tabComposerFromCheckOpacity, 0, contentFade);
            TabAddPlus.Opacity = Lerp(_tabComposerFromPlusOpacity, 1, plusFade);
        }
        else
        {
            var contentFade = EaseInOutCubic(Math.Clamp(progress / 0.42, 0, 1));
            var checkFade = EaseInOutCubic(Math.Clamp(progress / 0.62, 0, 1));
            TabAddContent.Opacity = Lerp(_tabComposerFromContentOpacity, 0, contentFade);
            TabAddCheckGlyph.Opacity = Lerp(_tabComposerFromCheckOpacity, 0, checkFade);
            TabAddSyncGlyph.Opacity = 0;
            TabAddPlus.Opacity = 0;
        }
    }

    private double TabComposerExpandedWidth()
    {
        var hostWidth = TabAddCard.Parent is FrameworkElement parent ? parent.ActualWidth : 0;
        if (hostWidth <= 0)
        {
            hostWidth = Root.ActualWidth;
        }

        return Math.Round(Math.Clamp(hostWidth - 36, 160, 360));
    }

    private Color TabComposerBaseColor()
    {
        if (ParseAppleBrush(ViewModel.SelectedCloudListColor) is SolidColorBrush { Color: var listColor })
        {
            return listColor;
        }

        return Application.Current.Resources["AccentBrush"] is SolidColorBrush { Color: var accentColor }
            ? accentColor
            : Color.FromArgb(255, 242, 201, 76);
    }

    private Color TabComposerSurfaceColor(Color accent)
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var neutral = dark
            ? Color.FromArgb(255, 32, 36, 42)
            : Color.FromArgb(255, 244, 246, 249);
        return Color.FromArgb(
            255,
            (byte)Math.Round((neutral.R * 0.92) + (accent.R * 0.08)),
            (byte)Math.Round((neutral.G * 0.92) + (accent.G * 0.08)),
            (byte)Math.Round((neutral.B * 0.92) + (accent.B * 0.08)));
    }

    private double TabComposerExpandedTintOpacity() =>
        Root.ActualTheme == ElementTheme.Dark ? 0.72 : 0.80;

    private static double Lerp(double from, double to, double progress) =>
        from + ((to - from) * progress);

    private static double EaseInOutCubic(double t) =>
        t < 0.5 ? 4 * t * t * t : 1 - (Math.Pow((-2 * t) + 2, 3) / 2);

    private static double EaseOutCubic(double t) =>
        1 - Math.Pow(1 - t, 3);
}
