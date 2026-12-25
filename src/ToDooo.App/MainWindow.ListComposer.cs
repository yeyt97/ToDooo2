using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ToDooo.Helpers;
using ToDooo.Views;
using Windows.System;
using Windows.UI;

namespace ToDooo;

public sealed partial class MainWindow
{
    private int _composerVersion;
    private RectangleClip? _composerClip;

    private void StartTabComposer(string draft = "")
    {
        if (_editor is not null)
        {
            TopmostDialogIfDocked(_editor);
            _editor.Activate();
            return;
        }

        if (ViewModel.TabComposerActive)
        {
            TabAddBox.Focus(FocusState.Programmatic);
            return;
        }

        if (ViewModel.IsAllListsSelected && ViewModel.CloudTabs.Count > 0)
        {
            ShowAddListPicker(draft);
            return;
        }

        if (ViewModel.SelectedCloudListId.Length == 0)
        {
            OpenReminderSettings();
            return;
        }

        ClearMultiSelection();
        if (SearchBar.Visibility == Visibility.Visible)
        {
            CloseSearchBar();
        }

        var surface = TabComposerSurfaceColor(TabComposerBaseColor());
        TabAddCard.Background = new AcrylicBrush
        {
            TintColor = surface,
            TintOpacity = Root.ActualTheme == ElementTheme.Dark ? 0.78 : 0.86,
            FallbackColor = surface,
        };
        TabAddBox.Text = draft;
        TabAddCard.Visibility = Visibility.Visible;
        UpdateComposerWidth();
        SetComposerOpen(true);
        if (draft.Length > 0)
        {
            TabAddBox.Select(draft.Length, 0);
        }
        if (!TabAddBox.Focus(FocusState.Programmatic))
        {
            var version = _composerVersion;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (version == _composerVersion && ViewModel.TabComposerActive)
                {
                    TabAddBox.Focus(FocusState.Programmatic);
                }
            });
        }
    }

    private void ShowAddListPicker(string draft)
    {
        var picker = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        foreach (var tab in ViewModel.CloudTabs)
        {
            var list = new MenuFlyoutItem { Text = tab.Title };
            list.Click += (_, _) =>
            {
                if (ViewModel.CloudTabs.Any(current => current.Id == tab.Id))
                {
                    SelectCloudTabWithTransition(tab);
                    StartTabComposer(draft);
                }
            };
            picker.Items.Add(list);
        }

        var anchor = ComposerHost.Visibility == Visibility.Visible ? FloatingAddButton : AllListsButton;
        picker.ShowAt(anchor);
    }

    private void ComposerHost_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (ViewModel.TabComposerActive)
        {
            UpdateComposerWidth();
        }
    }

    private void UpdateComposerWidth()
    {
        TabAddCard.Width = Math.Clamp(ComposerHost.ActualWidth, 160, 440);
    }

    private void TabAddBox_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_textComposing || args.Key is not (VirtualKey.Enter or VirtualKey.Escape))
        {
            return;
        }

        args.Handled = true;
        if (args.Key == VirtualKey.Enter)
        {
            CommitTabAddDraft();
        }
        else
        {
            CloseTabComposer();
        }
    }

    private void TabComposer_LostFocus(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.TabComposerActive)
        {
            return;
        }

        var version = _composerVersion;
        ScheduleComposerFocusCheck(
            () => version != _composerVersion ||
                IsWithinOrSelf(FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject, ComposerHost),
            CommitTabAddDraft,
            () =>
            {
                if (version == _composerVersion && ViewModel.TabComposerActive)
                {
                    TabAddBox.Focus(FocusState.Programmatic);
                }
            });
    }

    private void CloudTabAddButton_Click(object sender, RoutedEventArgs args)
    {
        if (ViewModel.TabComposerActive)
        {
            CommitTabAddDraft();
        }
        else
        {
            StartTabComposer();
        }
    }

    private async void TabAddEditButton_Click(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.TabComposerActive || ViewModel.SelectedCloudTab is not { } tab)
        {
            return;
        }

        var draft = TabAddBox.Text;
        var parsed = NaturalDateParser.ParseRich(draft.Trim(), DateTime.Now);
        SetComposerOpen(false);
        var version = _composerVersion;
        try
        {
            var dialog = new TodoEditorDialog(_settings, parsed.Title, parsed.DueAt, parsed.Recurrence,
                parsed.IsImportant, ViewModel.KnownAppleTags);
            if (await ShowEditorAsync(dialog))
            {
                AddTaskFromEditor(dialog, tab);
                return;
            }
        }
        catch (Exception exception)
        {
            ShowAlert($"新建待办失败：{exception.Message}");
        }

        if (version == _composerVersion && tab.Id == ViewModel.SelectedCloudListId &&
            SearchBar.Visibility != Visibility.Visible && !_exiting)
        {
            StartTabComposer(draft);
        }
    }

    private void CommitTabAddDraft()
    {
        if (!ViewModel.TabComposerActive)
        {
            return;
        }

        var title = TabAddBox.Text.Trim();
        if (title.Length > 0 && ViewModel.SelectedCloudTab is { } tab)
        {
            var parsed = NaturalDateParser.ParseRich(title, DateTime.Now);
            ViewModel.AddItem(tab.CreateItem(parsed.Title, parsed.DueAt, parsed.Recurrence, parsed.IsImportant));
            UpdateFilterVisuals();
            ScrollTodoListToEnd();
        }

        CloseTabComposer();
    }

    private void CloseTabComposer()
    {
        var restoreFocus = TabAddBox.FocusState != FocusState.Unfocused;
        SetComposerOpen(false);
        if (restoreFocus)
        {
            FloatingAddButton.Focus(FocusState.Programmatic);
        }
        DispatcherQueue.TryEnqueue(FlushDeferredAppleReload);
    }

    private void SetComposerOpen(bool open)
    {
        var version = ++_composerVersion;
        ViewModel.TabComposerActive = open;
        TabAddCard.IsHitTestVisible = open;
        TabAddBox.IsTabStop = open;
        TabAddEditButton.IsTabStop = open;
        TabAddBox.IsReadOnly = !open;
        TabAddPlus.Opacity = open ? 0 : 1;
        TabAddCheckGlyph.Opacity = open ? 1 : 0;
        var action = open ? "保存任务" : "添加任务";
        AutomationProperties.SetName(FloatingAddButton, action);
        ToolTipService.SetToolTip(FloatingAddButton, open ? "保存任务 (Enter)" : "添加任务 (Ctrl+N)");

        var button = ElementCompositionPreview.GetElementVisual(FloatingAddButton);
        var surface = ElementCompositionPreview.GetElementVisual(TabAddCard);
        var input = ElementCompositionPreview.GetElementVisual(TabAddContent);
        var radius = (float)FloatingAddButton.Height / 2;
        var scale = open ? 0.81f : 1f;
        var target = new Vector3(scale, scale, 1);
        button.CenterPoint = new Vector3(radius, radius, 0);
        if (!Motion.Enabled)
        {
            button.StopAnimation("Scale");
            input.StopAnimation("Opacity");
            button.Scale = target;
            input.Opacity = open ? 1 : 0;
            FinishComposerMotion(open);
            return;
        }

        var compositor = surface.Compositor;
        var easing = Motion.EaseOut(compositor);
        var duration = TimeSpan.FromMilliseconds(open ? 210 : 160);
        var width = (float)TabAddCard.Width;
        var collapsedLeft = width - radius * 2;
        if (_composerClip is null)
        {
            var corner = new Vector2(radius);
            _composerClip = compositor.CreateRectangleClip(open ? collapsedLeft : 0, 0, width, radius * 2, corner, corner, corner, corner);
            surface.Clip = _composerClip;
        }
        else
        {
            _composerClip.Right = width;
        }
        var reveal = compositor.CreateScalarKeyFrameAnimation();
        reveal.Duration = duration;
        reveal.InsertKeyFrame(1, open ? 0 : collapsedLeft, easing);

        var resize = compositor.CreateVector3KeyFrameAnimation();
        resize.Duration = duration;
        resize.InsertKeyFrame(1, target, easing);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = duration;
        if (open)
        {
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(0.32f, 0);
            fade.InsertKeyFrame(1, 1, easing);
        }
        else
        {
            fade.InsertKeyFrame(0.42f, 0, easing);
            fade.InsertKeyFrame(1, 0);
        }

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (version == _composerVersion)
            {
                FinishComposerMotion(open);
            }
        });
        _composerClip.StartAnimation("Left", reveal);
        button.StartAnimation("Scale", resize);
        input.StartAnimation("Opacity", fade);
        batch.End();
    }

    private void FinishComposerMotion(bool open)
    {
        ElementCompositionPreview.GetElementVisual(TabAddCard).Clip = null;
        _composerClip = null;
        if (!open)
        {
            TabAddCard.Visibility = Visibility.Collapsed;
            TabAddBox.Text = string.Empty;
        }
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

}
