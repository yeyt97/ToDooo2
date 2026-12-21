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
    private readonly Stopwatch _tabComposerClock = new();
    private double _tabComposerElapsedSeconds;
    private double _tabComposerLastFrameSeconds;
    private double _tabComposerDurationSeconds;
    private double _tabComposerFromWidth;
    private double _tabComposerToWidth;
    private double _tabComposerFromRadius;
    private double _tabComposerToRadius;
    private Color _tabComposerFromColor;
    private Color _tabComposerToColor;
    private double _tabComposerFromContentOpacity;
    private double _tabComposerFromPlusOpacity;
    private double _tabComposerFromCheckOpacity;
    private bool _tabComposerOpening;
    private bool _tabComposerFocusRequested;
    private bool _tabComposerRenderHooked;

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
            CommitListAdd(box, keepOpen: true);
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

        if (ViewModel.TabComposerActive && ReferenceEquals(_tabAddBox, TabAddBox))
        {
            FocusTabAddBox();
            return;
        }

        ViewModel.TabComposerActive = true;
        AnimateTabComposer(open: true);
        TabAddCard.UpdateLayout();
    }

    private void FocusTabAddBox()
    {
        if (!ViewModel.TabComposerActive)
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
            if (ViewModel.TabComposerActive && TabAddBox.IsLoaded)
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
            CommitTabAdd(box, keepOpen: true);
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
                if (ViewModel.TabComposerActive && box.IsLoaded)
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
        if (!ViewModel.TabComposerActive)
        {
            return;
        }

        CommitTabAdd(TabAddBox, keepOpen: false);
    }

    private void CommitTabAdd(TextBox box, bool keepOpen)
    {
        if (!ViewModel.TabComposerActive)
        {
            return;
        }

        var listId = ViewModel.SelectedCloudListId;
        var tab = ViewModel.CloudTabs.FirstOrDefault(candidate => candidate.Id == listId);
        var title = box.Text.Trim();
        TodoItem? addedItem = null;
        var startRect = default(Rect);
        if (title.Length > 0 && tab is not null)
        {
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
            if (!keepOpen)
            {
                startRect = BoundsInRoot(TabAddCard);
            }
            ViewModel.AddItem(item);
            if (ViewModel.Items.Contains(item))
            {
                addedItem = item;
            }
            box.Text = string.Empty;
            UpdateFilterVisuals();
        }

        if (keepOpen && ViewModel.TabComposerActive)
        {
            _tabAddBox = TabAddBox;
            DispatcherQueue.TryEnqueue(FocusTabAddBox);
            return;
        }

        if (!keepOpen && addedItem is not null &&
            TryStartComposerToTodoMorph(addedItem, startRect))
        {
            FinishTabComposerImmediately();
            return;
        }

        CloseTabComposer();
    }

    private void CloseTabComposer()
    {
        if (ViewModel.TabComposerActive)
        {
            ViewModel.TabComposerActive = false;
        }

        _tabAddBox = null;
        if (TabAddBox.Text.Length > 0)
        {
            TabAddBox.Text = string.Empty;
        }

        AnimateTabComposer(open: false);
    }

    private void FinishTabComposerImmediately()
    {
        if (ViewModel.TabComposerActive)
        {
            ViewModel.TabComposerActive = false;
        }

        _tabAddBox = null;
        if (TabAddBox.Text.Length > 0)
        {
            TabAddBox.Text = string.Empty;
        }

        if (_tabComposerRenderHooked)
        {
            _tabComposerRenderHooked = false;
            CompositionTarget.Rendering -= TabComposer_Rendering;
        }
        _tabComposerClock.Stop();

        TabAddCard.Visibility = Visibility.Collapsed;
        TabAddCard.Width = 42;
        TabAddCard.CornerRadius = new CornerRadius(21);
        TabAddContent.Opacity = 0;
        TabAddContent.IsHitTestVisible = false;
        TabAddPlus.Opacity = 1;
        TabAddCheckGlyph.Opacity = 0;
    }

    private void AnimateTabComposer(bool open)
    {
        var wasVisible = TabAddCard.Visibility == Visibility.Visible;
        if (!open && !wasVisible)
        {
            return;
        }

        var baseColor = TabComposerBaseColor();
        var startWidth = wasVisible ? TabAddCard.Width : 42;
        var startRadius = wasVisible ? TabAddCard.CornerRadius.TopLeft : 21;
        var startColor = wasVisible && TabAddCard.Background is SolidColorBrush current
            ? current.Color
            : baseColor;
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

        if (open)
        {
            TabAddCard.Visibility = Visibility.Visible;
            TabAddContent.IsHitTestVisible = true;
        }
        else
        {
            TabAddContent.IsHitTestVisible = false;
        }

        var brush = new SolidColorBrush(startColor);
        TabAddCard.Background = brush;

        _tabComposerOpening = open;
        _tabComposerFromWidth = Math.Max(42, startWidth);
        _tabComposerToWidth = open ? TabComposerExpandedWidth() : 42;
        _tabComposerFromRadius = Math.Clamp(startRadius, 14, 21);
        _tabComposerToRadius = open ? 14 : 21;
        _tabComposerFromColor = startColor;
        _tabComposerToColor = open ? TabComposerSurfaceColor(baseColor) : baseColor;
        _tabComposerFromContentOpacity = startContentOpacity;
        _tabComposerFromPlusOpacity = startPlusOpacity;
        _tabComposerFromCheckOpacity = startCheckOpacity;
        _tabComposerDurationSeconds = open ? 0.30 : 0.22;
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

        if (_tabComposerOpening && progress >= 0.86 && !_tabComposerFocusRequested)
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

        if (!_tabComposerOpening)
        {
            TabAddCard.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyTabComposerFrame(double progress)
    {
        var morph = EaseInOutCubic(progress);
        var width = Lerp(_tabComposerFromWidth, _tabComposerToWidth, morph);
        if (_tabComposerOpening)
        {
            width += Math.Sin(morph * Math.PI) * 3;
        }
        TabAddCard.Width = width;

        var radius = Lerp(_tabComposerFromRadius, _tabComposerToRadius, morph);
        TabAddCard.CornerRadius = new CornerRadius(radius);

        if (TabAddCard.Background is SolidColorBrush brush)
        {
            brush.Color = LerpColor(_tabComposerFromColor, _tabComposerToColor, morph);
        }

        if (_tabComposerOpening)
        {
            var plusFade = EaseInOutCubic(Math.Clamp((progress - 0.18) / 0.27, 0, 1));
            var checkFade = EaseOutCubic(Math.Clamp((progress - 0.46) / 0.30, 0, 1));
            var contentFade = EaseInOutCubic(Math.Clamp((progress - 0.52) / 0.34, 0, 1));
            TabAddPlus.Opacity = Lerp(_tabComposerFromPlusOpacity, 0, plusFade);
            TabAddCheckGlyph.Opacity = Lerp(_tabComposerFromCheckOpacity, 1, checkFade);
            TabAddContent.Opacity = Lerp(_tabComposerFromContentOpacity, 1, contentFade);
        }
        else
        {
            var contentFade = EaseInOutCubic(Math.Clamp(progress / 0.30, 0, 1));
            var plusFade = EaseOutCubic(Math.Clamp((progress - 0.52) / 0.33, 0, 1));
            TabAddContent.Opacity = Lerp(_tabComposerFromContentOpacity, 0, contentFade);
            TabAddCheckGlyph.Opacity = Lerp(_tabComposerFromCheckOpacity, 0, contentFade);
            TabAddPlus.Opacity = Lerp(_tabComposerFromPlusOpacity, 1, plusFade);
        }
    }

    private double TabComposerExpandedWidth()
    {
        var hostWidth = TabAddCard.Parent is FrameworkElement parent ? parent.ActualWidth : 0;
        if (hostWidth <= 0)
        {
            hostWidth = Root.ActualWidth;
        }

        return Math.Clamp(hostWidth - 36, 160, 360);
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

    private static Color TabComposerSurfaceColor(Color accent)
    {
        var neutral = Application.Current.Resources["ItemCardHoverBrush"] is SolidColorBrush { Color: var c }
            ? c
            : Color.FromArgb(30, 255, 255, 255);
        var alpha = (byte)Math.Clamp(neutral.A + 10, 34, 56);
        return Color.FromArgb(
            alpha,
            (byte)Math.Round((neutral.R * 0.72) + (accent.R * 0.28)),
            (byte)Math.Round((neutral.G * 0.72) + (accent.G * 0.28)),
            (byte)Math.Round((neutral.B * 0.72) + (accent.B * 0.28)));
    }

    private static Color LerpColor(Color from, Color to, double progress) =>
        Color.FromArgb(
            LerpChannel(from.A, to.A, progress),
            LerpChannel(from.R, to.R, progress),
            LerpChannel(from.G, to.G, progress),
            LerpChannel(from.B, to.B, progress));

    private static byte LerpChannel(byte from, byte to, double progress) =>
        (byte)Math.Clamp(Math.Round(from + ((to - from) * progress)), 0, 255);

    private static double Lerp(double from, double to, double progress) =>
        from + ((to - from) * progress);

    private static double EaseInOutCubic(double t) =>
        t < 0.5 ? 4 * t * t * t : 1 - (Math.Pow((-2 * t) + 2, 3) / 2);

    private static double EaseOutCubic(double t) =>
        1 - Math.Pow(1 - t, 3);
}
