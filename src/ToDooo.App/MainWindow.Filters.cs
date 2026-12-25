using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ToDooo.Helpers;
using ToDooo.Models;
using ToDooo.ViewModels;
using Windows.System;

namespace ToDooo;

public sealed partial class MainWindow : Window
{
    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBar.Visibility != Visibility.Visible)
        {
            OpenSearchBar();
        }
        else
        {
            CloseSearchBar();
        }
    }

    private bool _searchDismissHooked;

    private void OpenSearchBar()
    {
        if (!_searchDismissHooked)
        {
            _searchDismissHooked = true;
            Root.AddHandler(
                UIElement.PointerPressedEvent,
                new PointerEventHandler(Root_DismissEmptySearch_PointerPressed),
                handledEventsToo: true);
            Activated += (_, args) =>
            {
                if (args.WindowActivationState == WindowActivationState.Deactivated &&
                    SearchBar.Visibility == Visibility.Visible &&
                    SearchBox.Text.Length == 0)
                {
                    CloseSearchBar();
                }
            };
        }

        CommitTabAddDraft();
        ClearMultiSelection();
        if (SearchBar.Visibility != Visibility.Visible)
        {
            SearchBar.Visibility = Visibility.Visible;
            SearchIcon.Glyph = "\uE711";
            AutomationProperties.SetName(SearchButton, "关闭搜索");
            ToolTipService.SetToolTip(SearchButton, "关闭搜索 (Esc)");
            Motion.Enter(SearchBar, vertical: -4);
        }
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    private void Root_DismissEmptySearch_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (SearchBar.Visibility != Visibility.Visible || SearchBox.Text.Length > 0)
        {
            return;
        }

        var pos = e.GetCurrentPoint(Root).Position;
        if (IsPointInside(SearchBar, pos) || IsPointInside(SearchButton, pos))
        {
            return;
        }

        CloseSearchBar();
    }

    private bool IsPointInside(FrameworkElement element, Windows.Foundation.Point rootPos)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }

        var topLeft = element.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
        return rootPos.X >= topLeft.X && rootPos.X <= topLeft.X + element.ActualWidth &&
               rootPos.Y >= topLeft.Y && rootPos.Y <= topLeft.Y + element.ActualHeight;
    }

    private void CloseSearchBar()
    {
        SearchBox.Text = string.Empty;
        // 把还在排队的输入立刻作废，否则防抖会在 130ms 后拿旧关键词再筛一次。
        FlushPendingSearch();
        SearchBar.Visibility = Visibility.Collapsed;
        SearchIcon.Glyph = "\uE721";
        AutomationProperties.SetName(SearchButton, "搜索");
        ToolTipService.SetToolTip(SearchButton, "搜索 (Ctrl+F)");
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchDebounce;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearMultiSelection();
        ClearSearchButton.Visibility = SearchBox.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        // 逐字过滤会让列表每敲一个键就重建一次；停下来 130ms 再算，
        // 打字过程里几乎不再触发整表重排。
        _searchDebounce ??= DispatcherQueue.CreateTimer();
        _searchDebounce.Stop();
        _searchDebounce.Interval = TimeSpan.FromMilliseconds(130);
        _searchDebounce.IsRepeating = false;
        _searchDebounce.Tick -= SearchDebounce_Tick;
        _searchDebounce.Tick += SearchDebounce_Tick;
        _searchDebounce.Start();
    }

    private void SearchDebounce_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        FlushPendingSearch();
    }

    /// <summary>收起搜索条时立刻同步一次，别让防抖里的旧关键词残留。</summary>
    private void FlushPendingSearch()
    {
        _searchDebounce?.Stop();
        ViewModel.SetSearch(SearchBox.Text);
        UpdateListActions();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        FlushPendingSearch();
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseSearchBar();
            SearchButton.Focus(FocusState.Keyboard);
        }
    }

    private void NewTodoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        StartTabComposer();
    }

    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OpenSearchBar();
    }

    private void FilterAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ClearMultiSelection();
        CommitTabAddDraft();
        ViewModel.SetFilter(sender.Key switch
        {
            VirtualKey.Number1 => TodoFilter.All,
            VirtualKey.Number2 => TodoFilter.Active,
            VirtualKey.Number3 => TodoFilter.Important,
            VirtualKey.Number4 => TodoFilter.Done,
            _ => TodoFilter.All,
        });
        UpdateFilterVisuals();
    }

    private void BuildSmartViewChips()
    {
        SmartViewPanel.Children.Clear();
        _smartViewButtons.Clear();

        // 总开关关掉时整栏不显示，也不必再建按钮。
        if (!_settings.Current.SmartViewEnabled)
        {
            ViewModel.ClearSmartView();
            UpdateFilterRowVisibility();
            return;
        }

        foreach (var setting in _settings.Current.SmartViews)
        {
            if (!setting.Enabled || !Enum.IsDefined(typeof(SmartView), setting.View))
            {
                continue;
            }

            var view = (SmartView)setting.View;
            var button = new Button
            {
                Content = SmartViewInfo.Title(view),
                Tag = view,
                Style = (Style)Application.Current.Resources["SmartChipStyle"],
            };
            button.Click += SmartView_Click;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                button, $"视图 {SmartViewInfo.Title(view)}");
            _smartViewButtons.Add(button);
            SmartViewPanel.Children.Add(button);
        }

        if (!_smartViewButtons.Any(button => button.Tag is SmartView view && (int)view == ViewModel.SelectedSmartView))
        {
            ViewModel.ClearSmartView();
        }
        UpdateSmartViewVisuals();
        UpdateFilterRowVisibility();
    }

    private readonly List<Button> _doneRangeButtons = new();

    private static readonly (DoneRange Range, string Title)[] DoneRanges =
    {
        (DoneRange.All, "全部"),
        (DoneRange.Today, "今天"),
        (DoneRange.Yesterday, "昨天"),
        (DoneRange.ThisWeek, "本周"),
        (DoneRange.ThisMonth, "本月"),
    };

    /// <summary>「已完成」里的完成时间筛选，样式和智能视图 chip 一致。</summary>
    private void BuildDoneRangeChips()
    {
        DoneRangePanel.Children.Clear();
        _doneRangeButtons.Clear();

        foreach (var (range, title) in DoneRanges)
        {
            var button = new Button
            {
                Content = title,
                Tag = range,
                Style = (Style)Application.Current.Resources["SmartChipStyle"],
            };
            button.Click += DoneRange_Click;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"完成时间 {title}");
            _doneRangeButtons.Add(button);
            DoneRangePanel.Children.Add(button);
        }

        UpdateDoneRangeVisuals();
    }

    private void DoneRange_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DoneRange range })
        {
            ClearMultiSelection();
            ViewModel.SetDoneRange(range);
            Motion.Enter(TodoContentHost, vertical: 4);
            UpdateDoneRangeVisuals();
            UpdateListActions();
        }
    }

    private void UpdateDoneRangeVisuals()
    {
        foreach (var button in _doneRangeButtons)
        {
            var active = button.Tag is DoneRange range && (int)range == ViewModel.SelectedDoneRange;
            button.Background = active
                ? PaletteBrush("SegmentSelectedBrush")
                : PaletteBrush("TransparentBrush");
            button.Foreground = active
                ? PaletteBrush("TextPrimaryBrush")
                : PaletteBrush("TextSecondaryBrush");
        }
    }

    /// <summary>
    /// 智能视图与完成时间筛选共用同一行位置：未完成视图显示智能视图，
    /// 「已完成」显示时间筛选，两者互斥，避免下面的筛选栏跳动。
    /// </summary>
    private void UpdateFilterRowVisibility()
    {
        var done = ViewModel.Filter == TodoFilter.Done;
        var smartVisible = !done && _smartViewButtons.Count > 0;
        SmartViewPanel.Visibility = smartVisible ? Visibility.Visible : Visibility.Collapsed;
        ClearSmartViewButton.Visibility = Bind.VisibleWhen(smartVisible && ViewModel.SelectedSmartView >= 0);
        DoneRangePanel.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearSmartView_Click(object sender, RoutedEventArgs e)
    {
        var previous = _smartViewButtons.FirstOrDefault(button => button.Tag is SmartView view &&
            (int)view == ViewModel.SelectedSmartView);
        if (ClearSmartViewButton.FocusState == FocusState.Keyboard)
        {
            previous?.Focus(FocusState.Keyboard);
        }
        ClearMultiSelection();
        ViewModel.ClearSmartView();
        UpdateFilterVisuals();
        Motion.Enter(TodoContentHost, vertical: 4);
    }

    private void SmartView_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SmartView view })
        {
            ClearMultiSelection();
            ViewModel.ToggleSmartView(view);
            Motion.Enter(TodoContentHost, vertical: 4);
            UpdateFilterVisuals();
        }
    }

    private void UpdateSmartViewVisuals()
    {
        foreach (var button in _smartViewButtons)
        {
            var active = button.Tag is SmartView view && (int)view == ViewModel.SelectedSmartView;
            if (button.Tag is SmartView chipView)
            {
                var count = ViewModel.CountSmartView(chipView);
                var title = SmartViewInfo.Title(chipView);
                button.Content = $"{title}  {count}";
                AutomationProperties.SetName(button, $"{title}，共 {count} 项");
            }
            button.Background = active
                ? PaletteBrush("SegmentSelectedBrush")
                : PaletteBrush("TransparentBrush");
            button.Foreground = active
                ? PaletteBrush("TextPrimaryBrush")
                : PaletteBrush("TextSecondaryBrush");
        }
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.EmptyState == MainViewModel.EmptyReason.NoTodos)
        {
            StartTabComposer();
            return;
        }

        if (ViewModel.EmptyState == MainViewModel.EmptyReason.NoLists)
        {
            OpenReminderSettings();
            return;
        }

        ClearFilter_Click(sender, e);
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        ClearMultiSelection();
        ViewModel.ClearFilters();
        UpdateFilterVisuals();
        Motion.Enter(TodoContentHost, vertical: 4);
    }

    private bool _filterRefreshQueued;

    private void QueueFilterRefresh()
    {
        if (!_filterRefreshQueued)
        {
            _filterRefreshQueued = _dispatcher.TryEnqueue(() =>
            {
                if (_filterRefreshQueued && !_exiting)
                {
                    UpdateFilterVisuals();
                }
            });
        }
    }

    private void UpdateFilterVisuals()
    {
        _filterRefreshQueued = false;
        UpdateListActions();
        UpdateSmartViewVisuals();
        UpdateFilterRowVisibility();
        UpdateDoneRangeVisuals();
    }

    private void UpdateListActions()
    {
        CurrentFilterText.Text = ViewModel.Filter switch
        {
            TodoFilter.Active => "进行中",
            TodoFilter.Important => "重要",
            TodoFilter.Done => "已完成",
            _ => string.Empty,
        };
        var filtered = ViewModel.Filter != TodoFilter.All;
        var postpone = ViewModel.SelectedSmartView == (int)SmartView.Overdue && ViewModel.HasOverdue;
        ClearFilterButton.Visibility = Bind.VisibleWhen(filtered);
        ClearCompletedButton.Visibility = Bind.VisibleWhen(ViewModel.IsDoneView && ViewModel.HasCompleted);
        PostponeOverdueButton.Visibility = Bind.VisibleWhen(postpone);
        ListActions.Visibility = Bind.VisibleWhen(filtered || postpone);
    }

    private void PostponeOverdue_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingSearch();
        ClearMultiSelection();
        var count = ViewModel.RescheduleOverdueToToday(out var snapshot);
        UpdateFilterVisuals();
        if (count > 0)
        {
            ShowUndoPostpone($"已将 {count} 项逾期顺延到今天", snapshot);
        }
    }

}
