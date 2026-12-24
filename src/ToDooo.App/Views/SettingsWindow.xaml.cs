using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using ToDooo.Helpers;
using ToDooo.Interop;
using ToDooo.Models;
using ToDooo.Services;
using ToDooo.Services.ICloud;
using ToDooo.ViewModels;
using Reminders.Core;
using Windows.Graphics;
using Windows.UI;

namespace ToDooo.Views;

public sealed record TodoListOption(string Id, string Title);

/// <summary>外观 / 行为 / 数据设置。改动即时生效，窗口本身也跟随主题。</summary>
public sealed partial class SettingsWindow : Window
{
    private const int LogicalWidth = 780;
    private const int LogicalHeight = 660;

    /// <summary>侧栏完整宽度；窗口窄于此值时侧栏只留图标。</summary>
    private const double NavExpandedWidth = 196;
    private const double NavCompactWidth = 56;

    /// <summary>低于这个宽度，侧栏文字会被收起，只留图标。</summary>
    private const double NavCollapseThreshold = 620;

    private const int MinLogicalWidth = 460;
    private const int MinLogicalHeight = 480;

    private static readonly int[] LeadOptions = { 0, 5, 15, 30, 60 };
    private readonly SettingsService _settings;
    private readonly Action _settingsChanged;
    private readonly Action? _settingsChangedForExit;
    private readonly CalendarSyncService? _calendarSync;
    private readonly ICloudRemindersService? _icloud;
    private readonly Action? _switchAccount;
    private readonly Action? _todoListsChanged;
    private IReadOnlyList<TodoListOption> _todoLists;
    private JsonArray _managedTodoLists = new();
    private bool _todoListActionRunning;
    private bool _todoListsCanManage;
    private int _todoListLoadVersion;
    private bool _calendarReady;
    private bool _accountSignedOut;
    private bool _accountActionRunning;
    private OnboardingWindow? _reopenedOnboarding;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private SystemBackdropConfiguration? _backdropConfig;
    private DesktopAcrylicController? _acrylic;
    private bool _ready;
    private bool _closing;
    private bool _rebuildingSources;
    private int _navResizeHit;
    private NativeMethods.POINT _navResizeStartCursor;
    private NativeMethods.RECT _navResizeStartRect;

    public SettingsWindow(
        SettingsService settings,
        Action settingsChanged,
        CalendarSyncService? calendarSync = null,
        Action? exitRequested = null,
        IReadOnlyList<TodoListOption>? todoLists = null,
        ICloudRemindersService? icloud = null,
        Action? switchAccount = null,
        Action? todoListsChanged = null)
    {
        _settings = settings;
        _settingsChanged = settingsChanged;
        _calendarSync = calendarSync;
        _settingsChangedForExit = exitRequested;
        _todoLists = todoLists ?? Array.Empty<TodoListOption>();
        _icloud = icloud;
        _switchAccount = switchAccount;
        _todoListsChanged = todoListsChanged;

        InitializeComponent();
        Root.RequestedTheme = Appearance.ToElementTheme((ThemeMode)settings.Current.ThemeMode);
        ThemePalette.ApplyTextControlPalette(Root.Resources);

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));

        ConfigureWindow();

        AboutText.Text = $"版本 {AppInfo.DisplayVersion} · {(UpdateInstaller.IsInstalledCopy() ? "安装版" : "便携版")}";
#if DEBUG
        AboutText.Text = $"版本 {AppInfo.DisplayVersion} · 测试版";
#endif
        InitAiPage();

        ThemeBox.SelectedIndex = settings.Current.ThemeMode;
        var transparency = Math.Clamp(1.0 - settings.Current.WindowOpacity, 0.0, 0.9);
        OpacitySlider.Value = transparency;
        OpacityValue.Text = $"{Math.Round(transparency * 100)}%";
        StickyAcrylicToggle.IsOn = settings.Current.StickyAcrylicEnabled;
        StickyOpacityRow.Visibility = settings.Current.StickyAcrylicEnabled ? Visibility.Visible : Visibility.Collapsed;
        var stickyTransparency = Math.Clamp(1.0 - settings.Current.StickyOpacity, 0.0, 0.9);
        StickyOpacitySlider.Value = stickyTransparency;
        StickyOpacityValue.Text = $"{Math.Round(stickyTransparency * 100)}%";
        var stickyFontSize = Math.Clamp(settings.Current.StickyDefaultFontSize, 11.0, 20.0);
        StickyFontSizeSlider.Value = stickyFontSize;
        StickyFontSizeValue.Text = $"{stickyFontSize:0} px";
        StickyDefaultPinnedToggle.IsOn = settings.Current.StickyDefaultPinned;
        StickyRestoreToggle.IsOn = settings.Current.StickyRestoreOnStartup;
        StickyAutoDockTopToggle.IsOn = settings.Current.StickyAutoDockTop;
        CalendarTrayToggle.IsOn = settings.Current.CalendarTrayEnabled;
        StickyTrayToggle.IsOn = settings.Current.StickyTrayEnabled;
        BuildStickyColorSwatches();
        BuildTintSwatches();
        BuildAccentSwatches();
        StartupToggle.IsOn = StartupService.IsEnabled;
        AutoHideToggle.IsOn = settings.Current.AutoHide;
        AutoHideDelayBox.Value = Math.Clamp(settings.Current.AutoHideDelaySeconds, 0, 600);
        AutoHideDelayRow.Visibility = settings.Current.AutoHide ? Visibility.Visible : Visibility.Collapsed;
        SmartViewToggle.IsOn = settings.Current.SmartViewEnabled;
        SmartViewOptions.Visibility = settings.Current.SmartViewEnabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        DefaultTabBox.SelectedIndex = Math.Clamp(settings.Current.DefaultTab, 0, 3);
        AutoFoldSubtasksToggle.IsOn = settings.Current.AutoFoldCompletedSubtasks;
        PromptCompleteParentToggle.IsOn = settings.Current.PromptToCompleteParentTask;
        HotkeyBox.SelectedIndex = Math.Clamp(settings.Current.GlobalHotkeyMode, 0, 3);
        QuickAddHotkeyBox.SelectedIndex = Math.Clamp(settings.Current.QuickAddHotkeyMode, 0, 3);
        DeleteModeBox.SelectedIndex = settings.Current.ConfirmBeforeDelete ? 1 : 0;
        UndoToastSecondsBox.Value = Math.Clamp(settings.Current.UndoToastSeconds, 2, 30);
        UndoToastSecondsRow.Visibility = settings.Current.ConfirmBeforeDelete
            ? Visibility.Collapsed
            : Visibility.Visible;
        BuildSmartViewList();
        BuildTodoListOptions();
        LeadBox.SelectedIndex = Math.Max(0, Array.IndexOf(LeadOptions, settings.Current.ReminderLeadMinutes));
        LoadCalendarSettings();
        LoadPlaceSettings();
        UpdateAccountStatus();

        // 后台同步失败/恢复时，设置页开着也要跟着变：状态卡、按钮旁边那行、账号表单的可见性。
        if (_calendarSync is not null)
        {
            _calendarSync.StatusChanged += OnCalendarSyncStatusChanged;
        }

        // 后台检查发现过新版本时，进设置就能看到，不用再点一次检查。
        if (!string.IsNullOrWhiteSpace(settings.Current.PendingUpdateVersion))
        {
            UpdateStatusText.Text = $"发现新版本 {settings.Current.PendingUpdateVersion}，点「检查更新」可直接安装。";
        }

        // 首次显示前按初始宽度排一次侧栏，避免先宽后窄闪一下。
        UpdateNavLayout(LogicalWidth);
        UpdateNavSelectionVisuals(CurrentNavTag());

        _ready = true;
        if (_icloud is not null)
        {
            _icloud.EventReceived += OnICloudEvent;
        }
        _ = LoadTodoListsAsync();
        Closed += (_, _) =>
        {
            _closing = true;
            WindowCloak.Cancel(_hwnd, reveal: false);
            WindowAcrylic.DetachAndDispose(ref _acrylic, ref _backdropConfig);

            if (_calendarSync is not null)
            {
                _calendarSync.Repository.SourceVisibilityChanged -= OnSourceVisibilityChanged;
                _calendarSync.StatusChanged -= OnCalendarSyncStatusChanged;
            }
            if (_icloud is not null)
            {
                _icloud.EventReceived -= OnICloudEvent;
            }
        };

        // 日历筛选菜单里改的显示开关要立刻反映到这一页的勾选上。
        if (_calendarSync is not null)
        {
            _calendarSync.Repository.SourceVisibilityChanged += OnSourceVisibilityChanged;
        }
    }

    private void OnSourceVisibilityChanged(object? sender, string href)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_rebuildingSources)
            {
                return;
            }

            RebuildCalendarSources();
        });
    }

    public void ShowOver(AppWindow? owner)
    {
        // 先摆好位置和尺寸再显示：中途 Show 会让窗口按默认尺寸出现在旧位置，看着闪一下。
        MoveCenterOver(owner);
        ApplyLogicalSize(DpiScale.ForOwner(owner, _hwnd));
        MoveCenterOver(owner);
        WindowCloak.ShowCloaked(_hwnd, Root, DispatcherQueue, () =>
        {
            _appWindow.Show();
            Activate();
        });
    }

    private void ApplyLogicalSize(double scale)
    {
        _appWindow.Resize(new SizeInt32(
            (int)Math.Round(LogicalWidth * scale),
            (int)Math.Round(LogicalHeight * scale)));
    }

    /// <summary>系统主题变化时由主窗口调用，跟随系统模式下重刷本窗口外观。</summary>
    public void RefreshTheme()
    {
        Root.RequestedTheme = Appearance.ToElementTheme((ThemeMode)_settings.Current.ThemeMode);
        UpdateNavSelectionVisuals(CurrentNavTag());
        ApplyWindowMaterial();
    }

    private void ConfigureWindow()
    {
        _appWindow.Title = "设置";
        _appWindow.IsShownInSwitchers = false;

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            // 窗口要能改宽度（侧栏会随宽度收缩），但缩放由下面自己处理边缘命中：
            // 交给 presenter 的 IsResizable 会让系统在顶部留一条非客户区，
            // 无边框窗口上就表现成一条黑条。
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.PreferredMinimumWidth = MinLogicalWidth;
            presenter.PreferredMinimumHeight = MinLogicalHeight;
        }

        var style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_STYLE).ToInt64();
        style &= ~(NativeMethods.WS_THICKFRAME | NativeMethods.WS_DLGFRAME
            | NativeMethods.WS_CAPTION | NativeMethods.WS_BORDER);
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_STYLE, new IntPtr(style));

        var round = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(
            _hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        var noBorder = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(
            _hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));

        ExtendsContentIntoTitleBar = false;
        HeaderBar.Padding = new Thickness(18, 0, 10, 0);

        // 边缘缩放手势：无边框窗口要自己判定命中的边。
        Root.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(Root_NavResizePressed),
            handledEventsToo: true);
        Root.AddHandler(
            UIElement.PointerMovedEvent,
            new PointerEventHandler(Root_NavResizeMoved),
            handledEventsToo: true);
        Root.AddHandler(
            UIElement.PointerReleasedEvent,
            new PointerEventHandler(Root_NavResizeReleased),
            handledEventsToo: true);
        Root.PointerExited += (_, _) =>
        {
            if (_navResizeHit == 0)
            {
                Root.SetCursor(null);
            }
        };
        Root.SizeChanged += (_, args) => UpdateNavLayout(args.NewSize.Width);

        ApplyWindowMaterial();
    }

    // ---- 侧栏导航 + 响应式收缩 -------------------------------------------------

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        AppearancePage.Visibility = tag == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = tag == "general" ? Visibility.Visible : Visibility.Collapsed;
        RemindersPage.Visibility = tag == "reminders" ? Visibility.Visible : Visibility.Collapsed;
        CalendarPage.Visibility = tag == "calendar" ? Visibility.Visible : Visibility.Collapsed;
        StickyPage.Visibility = tag == "sticky" ? Visibility.Visible : Visibility.Collapsed;
        AiPage.Visibility = tag == "ai" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;

        SectionTitle.Text = tag switch
        {
            "appearance" => "外观",
            "reminders" => "提醒事项",
            "calendar" => "日历",
            "sticky" => "便签",
            "ai" => "AI",
            "about" => "关于",
            _ => "通用",
        };

        UpdateNavSelectionVisuals(tag);

        // 与 Twinkle Tray 的 pageSectionIn 一致：整页从下方 90px 处升起，0.6s 收尾，
        // 透明度在 80% 处就到 1，剩下的位移尾巴完全看得见，所以显得飘。
        if (_ready)
        {
            PlayPageRise(PageForTag(tag));
        }
    }

    private FrameworkElement PageForTag(string tag) => tag switch
    {
        "appearance" => AppearancePage,
        "reminders" => RemindersPage,
        "calendar" => CalendarPage,
        "sticky" => StickyPage,
        "ai" => AiPage,
        "about" => AboutPage,
        _ => GeneralPage,
    };

    /// <summary>
    /// 照搬 Twinkle Tray 的 <c>pageSectionIn</c>：
    /// <c>animation: 0.6s cubic-bezier(0.075, 0.82, 0.165, 1)</c>，
    /// 关键帧为 0% 透明 + 下移 90px、80% 完全不透明、100% 归位。
    /// </summary>
    private static void PlayPageRise(FrameworkElement element, float rise = 90f)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        // cubic-bezier(0.075, 0.82, 0.165, 1)：起手极快、尾巴很长。
        var ease = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.075f, 0.82f), new Vector2(0.165f, 1f));

        visual.StopAnimation("Translation");
        visual.StopAnimation("Opacity");

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0f, rise, 0f));
        slide.InsertKeyFrame(1f, Vector3.Zero, ease);
        slide.Duration = TimeSpan.FromMilliseconds(600);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(0.8f, 1f, ease);
        fade.InsertKeyFrame(1f, 1f);
        fade.Duration = TimeSpan.FromMilliseconds(600);

        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>侧栏选中态：整条高亮底色 + 左侧竖条 + 图标文字提亮，全部做渐变过渡。</summary>
    private void UpdateNavSelectionVisuals(string selectedTag)
    {
        // XAML 加载过程中 Checked 可能先于其它元素就绪触发，等全部就位后再画。
        if (NavGeneralBar is null || NavRemindersBar is null || NavCalendarBar is null || NavStickyBar is null ||
            NavAppearanceBar is null || NavAiBar is null)
        {
            return;
        }

        var resources = Application.Current.Resources;
        var accent = (Brush)resources["AccentBrush"];
        var primary = SolidColor(resources["TextPrimaryBrush"]);
        var secondary = SolidColor(resources["TextSecondaryBrush"]);
        var selectedBackground = SolidColor(resources["NavSelectedBrush"]);
        var clear = Color.FromArgb(0, 0, 0, 0);

        foreach (var nav in NavItems())
        {
            var selected = nav.Tag == selectedTag;
            // 强调色条本身跟着主题/自定义主题色走，这里每次重新取，别缓存旧画刷。
            nav.Bar.Background = accent;
            SetAccentBar(nav.Bar, selected, _ready);

            if (!_ready)
            {
                nav.Background.Color = selected ? selectedBackground : clear;
                nav.Foreground.Color = selected ? primary : secondary;
                continue;
            }

            AnimateBrushColor(nav.Background, selected ? selectedBackground : clear);
            AnimateBrushColor(nav.Foreground, selected ? primary : secondary);
        }
    }

    /// <summary>
    /// 强调条从左侧「长出来」，照抄 Twinkle Tray 的
    /// <c>::before { transform: scaleX(0); transform-origin: 0 50%; transition: transform .2s, opacity .2s }</c>。
    /// </summary>
    private static void SetAccentBar(Border bar, bool selected, bool animate)
    {
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        visual.CenterPoint = new Vector3(0f, (float)(bar.Height / 2), 0f);
        var target = new Vector3(selected ? 1f : 0f, 1f, 1f);

        if (!animate)
        {
            visual.StopAnimation("Scale");
            visual.Scale = target;
            return;
        }

        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f));

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0f, new Vector3(visual.Scale.X, 1f, 1f));
        scale.InsertKeyFrame(1f, target, ease);
        scale.Duration = TimeSpan.FromMilliseconds(200);
        visual.StartAnimation("Scale", scale);
    }

    private static Color SolidColor(object? resource) =>
        resource is SolidColorBrush { Color: var color } ? color : Colors.Transparent;

    private static void AnimateBrushColor(SolidColorBrush brush, Color to)
    {
        if (brush.Color == to)
        {
            return;
        }

        var animation = new ColorAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(200)),
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, brush);
        Storyboard.SetTargetProperty(animation, "Color");

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private sealed class NavItem
    {
        public required string Tag { get; init; }

        public required RadioButton Item { get; init; }

        public required Border Bar { get; init; }

        public required SolidColorBrush Background { get; init; }

        public required SolidColorBrush Foreground { get; init; }

        public required TextBlock Text { get; init; }

        public required Grid Content { get; init; }

        public required ColumnDefinition BarColumn { get; init; }

        public required ColumnDefinition IconColumn { get; init; }

        public required FontIcon Icon { get; init; }
    }

    private NavItem[]? _navItems;

    /// <summary>
    /// 每个导航项固定一份画刷：颜色在渐变里被反复改写，不能每次换新画刷，否则动画会断。
    /// </summary>
    private NavItem[] NavItems()
    {
        if (_navItems is not null)
        {
            return _navItems;
        }

        var secondary = SolidColor(Application.Current.Resources["TextSecondaryBrush"]);

        NavItem Make(
            string tag,
            RadioButton item,
            Border bar,
            FontIcon icon,
            TextBlock text,
            Grid content,
            ColumnDefinition barColumn,
            ColumnDefinition iconColumn)
        {
            var background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            var foreground = new SolidColorBrush(secondary);
            item.Background = background;
            icon.Foreground = foreground;
            text.Foreground = foreground;
            // 显隐完全交给 scaleX，这里把 XAML 里的 Opacity=0 打开。
            bar.Opacity = 1;
            return new NavItem
            {
                Tag = tag,
                Item = item,
                Bar = bar,
                Background = background,
                Foreground = foreground,
                Text = text,
                Content = content,
                BarColumn = barColumn,
                IconColumn = iconColumn,
                Icon = icon,
            };
        }

        _navItems = new[]
        {
            Make("general", NavGeneral, NavGeneralBar, NavGeneralIcon, NavGeneralText, NavGeneralGrid, NavGeneralBarColumn, NavGeneralIconColumn),
            Make("appearance", NavAppearance, NavAppearanceBar, NavAppearanceIcon, NavAppearanceText, NavAppearanceGrid, NavAppearanceBarColumn, NavAppearanceIconColumn),
            Make("reminders", NavReminders, NavRemindersBar, NavRemindersIcon, NavRemindersText, NavRemindersGrid, NavRemindersBarColumn, NavRemindersIconColumn),
            Make("calendar", NavCalendar, NavCalendarBar, NavCalendarIcon, NavCalendarText, NavCalendarGrid, NavCalendarBarColumn, NavCalendarIconColumn),
            Make("sticky", NavSticky, NavStickyBar, NavStickyIcon, NavStickyText, NavStickyGrid, NavStickyBarColumn, NavStickyIconColumn),
            Make("ai", NavAi, NavAiBar, NavAiIcon, NavAiText, NavAiGrid, NavAiBarColumn, NavAiIconColumn),
            Make("about", NavAbout, NavAboutBar, NavAboutIcon, NavAboutText, NavAboutGrid, NavAboutBarColumn, NavAboutIconColumn),
        };

        return _navItems;
    }

    private string CurrentNavTag() =>
        NavAppearance.IsChecked == true ? "appearance" :
        NavGeneral.IsChecked == true ? "general" :
        NavReminders.IsChecked == true ? "reminders" :
        NavSticky.IsChecked == true ? "sticky" :
        NavAi.IsChecked == true ? "ai" :
        NavAbout.IsChecked == true ? "about" : "calendar";

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _navAnimTimer;
    private int _navAnimStep;
    private double _navAnimFrom;
    private double _navAnimTo;
    private bool _navAnimCompact;
    private bool _navCompact;
    private const int NavAnimSteps = 10;

    /// <summary>窗口变窄时收掉侧栏文字只留图标；伸缩做成分段过渡，而不是瞬间缩掉。</summary>
    private void UpdateNavLayout(double widthDip)
    {
        if (widthDip <= 0)
        {
            return;
        }

        // SizeChanged 传进来的已经是 DIP，不要再除缩放，否则高 DPI 下会误判成窄屏。
        var compact = widthDip < NavCollapseThreshold;
        var target = compact ? NavCompactWidth : NavExpandedWidth;
        if (compact == _navCompact && _navAnimTimer is null &&
            Math.Abs(NavColumn.Width.Value - target) < 0.5)
        {
            return;
        }

        _navCompact = compact;
        _navAnimCompact = compact;
        _navAnimFrom = NavColumn.Width.Value;
        _navAnimTo = target;
        _navAnimStep = 0;

        // 展开时立刻显示文字（靠裁剪慢慢露出来）；收起时等动画结束再隐藏。
        if (!compact)
        {
            foreach (var item in NavItems())
            {
                item.Text.Visibility = Visibility.Visible;
            }
        }

        // 图标在收起态居中，动画一开始就切好，避免过程中左右乱跳。
        // 收起时把左侧 4px 指示条列收掉、间距归零，否则图标会被推到裁剪边缘露出半截。
        // 全部遍历 NavItems()，避免以后加导航项时漏掉某一项导致它被裁一半。
        foreach (var item in NavItems())
        {
            item.Icon.Margin = new Thickness(0);
            item.Content.ColumnSpacing = compact ? 0 : 12;
            item.BarColumn.Width = compact ? new GridLength(0) : new GridLength(4);
            item.IconColumn.Width = compact ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            item.Icon.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }

        NavPanel.Margin = compact
            ? new Thickness(6, 4, 6, 0)
            : new Thickness(12, 4, 8, 0);

        if (_navAnimTimer is null)
        {
            _navAnimTimer = DispatcherQueue.CreateTimer();
            _navAnimTimer.Interval = TimeSpan.FromMilliseconds(14);
            _navAnimTimer.Tick += (_, _) => OnNavAnimTick();
        }

        _navAnimTimer.Start();
        ApplyNavFrame(_navAnimFrom);
    }

    private void OnNavAnimTick()
    {
        _navAnimStep++;
        var t = Math.Min(1.0, (double)_navAnimStep / NavAnimSteps);
        // ease-out，收尾更柔和
        var eased = 1 - Math.Pow(1 - t, 3);
        var width = _navAnimFrom + (_navAnimTo - _navAnimFrom) * eased;
        ApplyNavFrame(width);

        if (_navAnimStep >= NavAnimSteps)
        {
            _navAnimTimer?.Stop();
            ApplyNavFrame(_navAnimTo);
            if (_navAnimCompact)
            {
                foreach (var item in NavItems())
                {
                    item.Text.Visibility = Visibility.Collapsed;
                }
            }
        }
    }

    /// <summary>按当前宽度落列宽并裁剪侧栏内容，文字随宽度被一点点裁掉而不是直接消失。</summary>
    private void ApplyNavFrame(double width)
    {
        NavColumn.Width = new GridLength(width);
        var height = NavPanel.ActualHeight > 0 ? NavPanel.ActualHeight : 320;
        // 裁剪宽度取侧栏整宽：NavPanel 自身已有左右外边距，再减宽度会把图标切掉一截。
        NavPanel.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, Math.Max(0, width), height),
        };
    }

    private int EdgeHit(Windows.Foundation.Point point)
    {
        const double edge = 6;
        var left = point.X < edge;
        var right = point.X > Root.ActualWidth - edge;
        var top = point.Y < edge;
        var bottom = point.Y > Root.ActualHeight - edge;

        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => NativeMethods.HTTOPLEFT,
            (_, true, true, _) => NativeMethods.HTTOPRIGHT,
            (true, _, _, true) => NativeMethods.HTBOTTOMLEFT,
            (_, true, _, true) => NativeMethods.HTBOTTOMRIGHT,
            (true, _, _, _) => NativeMethods.HTLEFT,
            (_, true, _, _) => NativeMethods.HTRIGHT,
            (_, _, true, _) => NativeMethods.HTTOP,
            (_, _, _, true) => NativeMethods.HTBOTTOM,
            _ => 0,
        };
    }

    private void Root_NavResizePressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var local = e.GetCurrentPoint(Root).Position;
        var hit = EdgeHit(local);
        if (hit == 0)
        {
            return;
        }

        // 在标题栏里按下时交给标题栏拖动，避免拖窗和缩放打架。
        if (local.Y < HeaderBar.ActualHeight)
        {
            return;
        }

        if (!NativeMethods.GetCursorPos(out _navResizeStartCursor) ||
            !NativeMethods.GetWindowRect(_hwnd, out _navResizeStartRect))
        {
            return;
        }

        _navResizeHit = hit;
        Root.CapturePointer(e.Pointer);
        ApplyResizeCursor(hit);
        e.Handled = true;
    }

    private void Root_NavResizeMoved(object sender, PointerRoutedEventArgs e)
    {
        var local = e.GetCurrentPoint(Root).Position;
        if (_navResizeHit == 0)
        {
            ApplyResizeCursor(EdgeHit(local));
            return;
        }

        if (!NativeMethods.GetCursorPos(out var cursor))
        {
            return;
        }

        var scale = NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        var minWidth = (int)Math.Round(MinLogicalWidth * scale);
        var minHeight = (int)Math.Round(MinLogicalHeight * scale);
        var dx = cursor.X - _navResizeStartCursor.X;
        var dy = cursor.Y - _navResizeStartCursor.Y;

        var left = _navResizeStartRect.Left;
        var top = _navResizeStartRect.Top;
        var right = _navResizeStartRect.Right;
        var bottom = _navResizeStartRect.Bottom;

        if (_navResizeHit is NativeMethods.HTLEFT or NativeMethods.HTTOPLEFT or NativeMethods.HTBOTTOMLEFT)
        {
            left = Math.Min(_navResizeStartRect.Left + dx, _navResizeStartRect.Right - minWidth);
        }

        if (_navResizeHit is NativeMethods.HTRIGHT or NativeMethods.HTTOPRIGHT or NativeMethods.HTBOTTOMRIGHT)
        {
            right = Math.Max(_navResizeStartRect.Right + dx, _navResizeStartRect.Left + minWidth);
        }

        if (_navResizeHit is NativeMethods.HTTOP or NativeMethods.HTTOPLEFT or NativeMethods.HTTOPRIGHT)
        {
            top = Math.Min(_navResizeStartRect.Top + dy, _navResizeStartRect.Bottom - minHeight);
        }

        if (_navResizeHit is NativeMethods.HTBOTTOM or NativeMethods.HTBOTTOMLEFT or NativeMethods.HTBOTTOMRIGHT)
        {
            bottom = Math.Max(_navResizeStartRect.Bottom + dy, _navResizeStartRect.Top + minHeight);
        }

        NativeMethods.SetWindowPos(
            _hwnd, IntPtr.Zero, left, top, right - left, bottom - top,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        e.Handled = true;
    }

    private void Root_NavResizeReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_navResizeHit == 0)
        {
            return;
        }

        _navResizeHit = 0;
        Root.ReleasePointerCapture(e.Pointer);
        ApplyResizeCursor(EdgeHit(e.GetCurrentPoint(Root).Position));
        e.Handled = true;
    }

    private void ApplyResizeCursor(int hit)
    {
        Root.SetCursor(hit switch
        {
            NativeMethods.HTLEFT or NativeMethods.HTRIGHT => Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast,
            NativeMethods.HTTOP or NativeMethods.HTBOTTOM => Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth,
            NativeMethods.HTTOPLEFT or NativeMethods.HTBOTTOMRIGHT => Microsoft.UI.Input.InputSystemCursorShape.SizeNorthwestSoutheast,
            NativeMethods.HTTOPRIGHT or NativeMethods.HTBOTTOMLEFT => Microsoft.UI.Input.InputSystemCursorShape.SizeNortheastSouthwest,
            _ => null,
        });
    }

    private bool? _lastDarkMode;

    private void ApplyWindowMaterial()
    {
        var dark = Appearance.IsDark((ThemeMode)_settings.Current.ThemeMode);
        if (_lastDarkMode != dark)
        {
            _lastDarkMode = dark;
            var darkFlag = dark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(
                _hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));
        }

        if (_acrylic is null)
        {
            _backdropConfig = new SystemBackdropConfiguration
            {
                IsInputActive = true,
                Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light,
            };
            _acrylic = WindowAcrylic.Apply(
                this, Appearance.TintForOpacity(_settings.Current.WindowOpacity), dark, _backdropConfig,
                (Appearance.TintMode)Math.Clamp(_settings.Current.WindowTintMode, 0, Appearance.TintCount - 1), _settings.Current.CustomTintColor);
            return;
        }

        WindowAcrylic.ApplyTint(_acrylic, Appearance.TintForOpacity(_settings.Current.WindowOpacity), dark,
            (Appearance.TintMode)Math.Clamp(_settings.Current.WindowTintMode, 0, Appearance.TintCount - 1), _settings.Current.CustomTintColor);
        if (_backdropConfig is not null)
        {
            _backdropConfig.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        }
    }

    private bool _dragging;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.RECT _dragStartRect;

    private void HeaderBar_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Helpers.WindowDragHelper.TryBeginTouchDrag(_hwnd, Root, (UIElement)sender, e))
        {
            return;
        }

        if (!Helpers.WindowDragHelper.IsPrimaryPointerPressed((UIElement)sender, e) ||
            !Helpers.WindowDragHelper.TryGetScreenPoint(_hwnd, Root, e, out _dragStartCursor) ||
            !NativeMethods.GetWindowRect(_hwnd, out _dragStartRect))
        {
            return;
        }

        _dragging = ((UIElement)sender).CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void HeaderBar_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (Helpers.WindowDragHelper.TryMoveTouchDrag(_hwnd, Root, e))
        {
            return;
        }

        if (!_dragging)
        {
            return;
        }

        if (Helpers.WindowDragHelper.TryGetScreenPoint(_hwnd, Root, e, out var cursor))
        {
            NativeMethods.SetWindowPos(
                _hwnd, IntPtr.Zero,
                _dragStartRect.Left + cursor.X - _dragStartCursor.X,
                _dragStartRect.Top + cursor.Y - _dragStartCursor.Y,
                _dragStartRect.Right - _dragStartRect.Left,
                _dragStartRect.Bottom - _dragStartRect.Top,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        e.Handled = true;
    }

    private void HeaderBar_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (Helpers.WindowDragHelper.TryEndTouchDrag(_hwnd, e))
        {
            return;
        }

        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void HeaderBar_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        Helpers.WindowDragHelper.CancelTouchDrag(_hwnd);
    }

    private void MoveCenterOver(AppWindow? owner)
    {
        var size = _appWindow.Size;
        var point = new PointInt32(0, 0);
        var placed = false;

        if (owner is not null)
        {
            var ownerHwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(owner.Id);
            if (NativeMethods.GetWindowRect(ownerHwnd, out var rect))
            {
                point = new PointInt32(
                    rect.Left + ((rect.Right - rect.Left) - size.Width) / 2,
                    rect.Top + ((rect.Bottom - rect.Top) - size.Height) / 2);
                placed = true;
            }
        }

        var area = DisplayArea.GetFromPoint(point, DisplayAreaFallback.Nearest).WorkArea;
        if (!placed)
        {
            point = new PointInt32(
                area.X + ((area.Width - size.Width) / 2),
                area.Y + ((area.Height - size.Height) / 2));
        }

        _appWindow.Move(new PointInt32(
            Math.Clamp(point.X, area.X, area.X + Math.Max(0, area.Width - size.Width)),
            Math.Clamp(point.Y, area.Y, area.Y + Math.Max(0, area.Height - size.Height))));
    }

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.ThemeMode = ThemeBox.SelectedIndex;
        _settings.Save();
        Root.RequestedTheme = Appearance.ToElementTheme((ThemeMode)ThemeBox.SelectedIndex);
        ApplyWindowMaterial();

        // 深浅主题下底色是两个色值，切换后色块要重画才所见即所得。
        BuildTintSwatches();
        BuildAccentSwatches();
        _settingsChanged();
    }

    private readonly List<Button> _tintSwatches = new();
    private Button? _customTintButton;

    /// <summary>
    /// 底色用色块预览：每个方案画成一个半深半浅的圆片（左深右浅），
    /// 这样不管当前是什么主题，九种底色的色相差别都一眼能分辨出来。
    /// </summary>
    private void BuildTintSwatches()
    {
        TintSwatchPanel.Children.Clear();
        _tintSwatches.Clear();
        // 用了自定义色时，预设色块都不高亮。
        var hasCustom = _settings.Current.CustomTintColor is { Length: > 0 };
        var selected = hasCustom
            ? -1
            : Math.Clamp(_settings.Current.WindowTintMode, 0, Appearance.TintCount - 1);

        for (var i = 0; i < Appearance.TintCount; i++)
        {
            var index = i;
            var (darkTint, _) = Appearance.TintColors((Appearance.TintMode)i, dark: true);
            var (lightTint, _) = Appearance.TintColors((Appearance.TintMode)i, dark: false);

            // 上深下浅的双色圆片：一眼看出这个方案在两种主题下的样子。
            var dot = new Grid
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 26, 26) },
            };
            dot.Children.Add(new Border
            {
                Background = new SolidColorBrush(Solid(darkTint)),
                VerticalAlignment = VerticalAlignment.Top,
                Height = 13,
            });
            dot.Children.Add(new Border
            {
                Background = new SolidColorBrush(Solid(lightTint)),
                VerticalAlignment = VerticalAlignment.Bottom,
                Height = 13,
            });
            dot.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
            });

            var button = new Button
            {
                Width = 38,
                Height = 38,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Background = index == selected
                    ? (Brush)Application.Current.Resources["SegmentSelectedBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(19),
                Content = dot,
                Tag = index,
            };
            ToolTipService.SetToolTip(button, Appearance.TintNames[i]);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                button, $"底色 {Appearance.TintNames[i]}");
            button.Click += TintSwatch_Click;

            _tintSwatches.Add(button);
            TintSwatchPanel.Children.Add(button);
        }

        // 最后一个是自定义色入口：与主题色的自定义调色盘按钮保持一致。
        var paletteColor = hasCustom && Appearance.CustomTintColors(_settings.Current.CustomTintColor, dark: true) is { } customTint
            ? Solid(customTint.Tint)
            : Color.FromArgb(0x30, 0x80, 0x80, 0x80);
        _customTintButton = CreateAccentSwatchButton(
            paletteColor,
            hasCustom ? "自定义颜色（点击修改）" : "自定义颜色",
            selected: hasCustom,
            glyph: "\uE790",
            onClick: () => _ = PickCustomTintAsync());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_customTintButton, "底色 自定义颜色");
        TintSwatchPanel.Children.Add(_customTintButton);
    }

    /// <summary>调色盘：选一个任意颜色作为底色，选完立刻生效。</summary>
    private async Task PickCustomTintAsync()
    {
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Box,
        };

        if (Appearance.CustomTintColors(_settings.Current.CustomTintColor, dark: true) is { } current)
        {
            picker.Color = current.Tint;
        }

        var dialog = CreateDialog("自定义底色", picker, "使用这个颜色", closeText: "取消", secondaryText: "恢复预设");

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            var c = picker.Color;
            _settings.Current.CustomTintColor = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        else if (result == ContentDialogResult.Secondary)
        {
            _settings.Current.CustomTintColor = string.Empty;
        }
        else
        {
            return;
        }

        _settings.Save();
        BuildTintSwatches();
        BuildAccentSwatches();
        ApplyWindowMaterial();
        _settingsChanged();
    }

    private static readonly (string Name, string Hex)[] AccentPresets =
    {
        ("钴蓝", "#4D8FE3"),
        ("紫罗兰", "#8B6CE8"),
        ("青绿", "#2AA8A8"),
        ("翠绿", "#3BA55D"),
        ("琥珀", "#E88B3A"),
        ("玫红", "#E35D8B"),
    };

    private void BuildAccentSwatches()
    {
        AccentSwatchPanel.Children.Clear();

        var currentHex = (_settings.Current.CustomAccentColor ?? string.Empty).Trim();
        var isSystem = currentHex.Length == 0;
        var matchedPreset = false;

        var systemAccent = new Windows.UI.ViewManagement.UISettings()
            .GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);

        // 第一个：跟随系统主题色。
        AccentSwatchPanel.Children.Add(CreateAccentSwatchButton(
            systemAccent,
            "跟随系统主题色",
            selected: isSystem,
            glyph: "\uE770",
            onClick: () => ApplyCustomAccent(string.Empty)));

        foreach (var (name, hex) in AccentPresets)
        {
            var isSelected = !isSystem && string.Equals(currentHex, hex, StringComparison.OrdinalIgnoreCase);
            if (isSelected)
            {
                matchedPreset = true;
            }

            if (!App.TryParseHexColor(hex, out var presetColor))
            {
                continue;
            }

            var capturedHex = hex;
            AccentSwatchPanel.Children.Add(CreateAccentSwatchButton(
                presetColor,
                name,
                selected: isSelected,
                glyph: null,
                onClick: () => ApplyCustomAccent(capturedHex)));
        }

        // 最后一个：自定义调色盘。
        Color customColor = default;
        var hasArbitraryCustom = !isSystem && !matchedPreset && App.TryParseHexColor(currentHex, out customColor);
        var paletteColor = hasArbitraryCustom
            ? customColor
            : Color.FromArgb(0x30, 0x80, 0x80, 0x80);
        AccentSwatchPanel.Children.Add(CreateAccentSwatchButton(
            paletteColor,
            "自定义主题色…",
            selected: hasArbitraryCustom,
            glyph: "\uE790",
            onClick: () => _ = PickCustomAccentAsync()));
    }

    private Button CreateAccentSwatchButton(
        Color dotColor,
        string tooltip,
        bool selected,
        string? glyph,
        Action onClick)
    {
        var dot = new Grid
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(dotColor),
        };
        dot.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
        });

        if (glyph is not null)
        {
            dot.Children.Add(new FontIcon
            {
                Glyph = glyph,
                FontSize = 12,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var button = new Button
        {
            Width = 38,
            Height = 38,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = selected
                ? (Brush)Application.Current.Resources["SegmentSelectedBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(19),
            Content = dot,
        };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tooltip);
        button.Click += (_, _) => onClick();
        return button;
    }

    private void ApplyCustomAccent(string hex)
    {
        _settings.Current.CustomAccentColor = hex;
        _settings.Save();
        App.ApplyAccentColor(hex);
        // 触发 WinUI 原生控件（ToggleSwitch / Slider / AccentButton）重新解析 ThemeResource。
        var prevTheme = Root.RequestedTheme;
        Root.RequestedTheme = prevTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = prevTheme;
        BuildAccentSwatches();
        _settingsChanged();
    }

    private async Task PickCustomAccentAsync()
    {
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Box,
        };

        if (App.TryParseHexColor(_settings.Current.CustomAccentColor, out var current))
        {
            picker.Color = current;
        }
        else if (Application.Current.Resources["AccentBrush"] is SolidColorBrush brush)
        {
            picker.Color = brush.Color;
        }

        var dialog = CreateDialog("自定义主题色", picker, "使用这个颜色", closeText: "取消", secondaryText: "跟随系统");
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            var c = picker.Color;
            ApplyCustomAccent($"#{c.R:X2}{c.G:X2}{c.B:X2}");
        }
        else if (result == ContentDialogResult.Secondary)
        {
            ApplyCustomAccent(string.Empty);
        }
    }

    private static Color Solid(Windows.UI.Color color) =>
        Color.FromArgb(255, color.R, color.G, color.B);

    private void TintSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index })
        {
            return;
        }

        _settings.Current.WindowTintMode = Math.Clamp(index, 0, Appearance.TintCount - 1);
        // 选预设就意味着放弃自定义色。
        _settings.Current.CustomTintColor = string.Empty;
        _settings.Save();

        BuildTintSwatches();
        ApplyWindowMaterial();
        _settingsChanged();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _opacityDebounce;

    private void ScheduleOpacityCommit()
    {
        if (_opacityDebounce is null)
        {
            _opacityDebounce = DispatcherQueue.CreateTimer();
            _opacityDebounce.Interval = TimeSpan.FromMilliseconds(150);
            _opacityDebounce.IsRepeating = false;
            _opacityDebounce.Tick += (_, _) =>
            {
                ApplyWindowMaterial();
                _settings.Save();
                _settingsChanged();
            };
        }

        _opacityDebounce.Stop();
        _opacityDebounce.Start();
    }

    private void OpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        OpacityValue.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (!_ready)
        {
            return;
        }

        _settings.Current.WindowOpacity = Math.Clamp(1.0 - e.NewValue, 0.1, 1.0);
        // 拖动期间只更新数值，停手 150ms 后再统一刷新亚克力材质与落盘，彻底避免 DWM 频繁重合成卡顿。
        ScheduleOpacityCommit();
    }

    private void StickyAcrylicToggle_Toggled(object sender, RoutedEventArgs e)
    {
        StickyOpacityRow.Visibility = StickyAcrylicToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        if (!_ready)
        {
            return;
        }

        _settings.Current.StickyAcrylicEnabled = StickyAcrylicToggle.IsOn;
        _settings.Save();
        _settingsChanged();
    }

    private void StickyOpacitySlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        StickyOpacityValue.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (!_ready)
        {
            return;
        }

        _settings.Current.StickyOpacity = Math.Clamp(1.0 - e.NewValue, 0.1, 1.0);
        ScheduleOpacityCommit();
    }

    private void BuildStickyColorSwatches()
    {
        StickyColorSwatchPanel.Children.Clear();
        var current = StickyColorTheme.Resolve(_settings.Current.StickyDefaultColor).Key;
        foreach (var theme in StickyColorTheme.All)
        {
            var isSelected = string.Equals(theme.Key, current, StringComparison.OrdinalIgnoreCase);
            var dot = new Grid { Width = 24, Height = 24 };
            dot.Children.Add(new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(theme.Swatch),
                BorderBrush = isSelected
                    ? new SolidColorBrush(Microsoft.UI.Colors.White)
                    : new SolidColorBrush(Windows.UI.Color.FromArgb(60, 0, 0, 0)),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
            });

            if (isSelected)
            {
                dot.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            var btn = new Button
            {
                Width = 28,
                Height = 28,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Content = dot,
            };
            ToolTipService.SetToolTip(btn, theme.Name);
            btn.Click += (_, _) =>
            {
                _settings.Current.StickyDefaultColor = theme.Key;
                _settings.Save();
                BuildStickyColorSwatches();
            };
            StickyColorSwatchPanel.Children.Add(btn);
        }
    }

    private void StickyFontSizeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        StickyFontSizeValue.Text = $"{Math.Round(e.NewValue):0} px";
        if (!_ready)
        {
            return;
        }

        _settings.Current.StickyDefaultFontSize = Math.Clamp(Math.Round(e.NewValue), 11.0, 20.0);
        _settings.Save();
    }

    private void StickyDefaultPinnedToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.StickyDefaultPinned = StickyDefaultPinnedToggle.IsOn;
        _settings.Save();
    }

    private void StickyRestoreToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.StickyRestoreOnStartup = StickyRestoreToggle.IsOn;
        _settings.Save();
    }

    private void StickyAutoDockTopToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.StickyAutoDockTop = StickyAutoDockTopToggle.IsOn;
        _settings.Save();
        _settingsChanged();
    }

    private void TrayOptions_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.CalendarTrayEnabled = CalendarTrayToggle.IsOn;
        _settings.Current.StickyTrayEnabled = StickyTrayToggle.IsOn;
        _settings.Save();
        _settingsChanged();
    }

    private void OpenStickyFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = System.IO.Path.Combine(AppPaths.Root, "notes");
        System.IO.Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true,
        });
    }

    private void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        StartupService.SetEnabled(StartupToggle.IsOn);
    }

    private void AutoHideToggle_Toggled(object sender, RoutedEventArgs e)
    {
        AutoHideDelayRow.Visibility = AutoHideToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;

        if (!_ready)
        {
            return;
        }

        _settings.Current.AutoHide = AutoHideToggle.IsOn;
        _settings.Save();
        _settingsChanged();
    }

    private void AutoHideDelayBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || double.IsNaN(args.NewValue))
        {
            return;
        }

        _settings.Current.AutoHideDelaySeconds =
            Math.Clamp((int)Math.Round(args.NewValue), 0, 600);
        _settings.Save();
        _settingsChanged();
    }

    private void SmartViewToggle_Toggled(object sender, RoutedEventArgs e)
    {
        SmartViewOptions.Visibility = SmartViewToggle.IsOn
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!_ready)
        {
            return;
        }

        _settings.Current.SmartViewEnabled = SmartViewToggle.IsOn;
        _settings.Save();
        _settingsChanged();
    }

    private void DefaultTabBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || DefaultTabBox.SelectedIndex < 0)
        {
            return;
        }

        _settings.Current.DefaultTab = DefaultTabBox.SelectedIndex;
        _settings.Save();
    }

    private void AutoFoldSubtasksToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready || _settings.Current.AutoFoldCompletedSubtasks == AutoFoldSubtasksToggle.IsOn)
        {
            return;
        }

        _settings.Current.AutoFoldCompletedSubtasks = AutoFoldSubtasksToggle.IsOn;
        _settings.Save();
        _settingsChanged();
    }

    private void PromptCompleteParentToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready || _settings.Current.PromptToCompleteParentTask == PromptCompleteParentToggle.IsOn)
        {
            return;
        }

        _settings.Current.PromptToCompleteParentTask = PromptCompleteParentToggle.IsOn;
        _settings.Save();
    }

    private void BuildSmartViewList()
    {
        NormalizeSmartViews();
        SmartViewList.Children.Clear();

        var views = _settings.Current.SmartViews;
        for (var i = 0; i < views.Count; i++)
        {
            var index = i;
            var setting = views[i];
            if (!Enum.IsDefined(typeof(SmartView), setting.View))
            {
                continue;
            }

            var check = new CheckBox
            {
                Content = SmartViewInfo.Title((SmartView)setting.View),
                IsChecked = setting.Enabled,
                MinWidth = 0,
                Margin = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            check.Click += (_, _) =>
            {
                setting.Enabled = check.IsChecked == true;
                SaveSmartViews();
            };

            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var up = CreateArrowButton("\uE70E", index > 0, "上移");
            up.Click += (_, _) => MoveSmartView(index, -1);
            Grid.SetColumn(up, 1);

            var down = CreateArrowButton("\uE70D", index < views.Count - 1, "下移");
            down.Click += (_, _) => MoveSmartView(index, 1);
            Grid.SetColumn(down, 2);

            row.Children.Add(check);
            row.Children.Add(up);
            row.Children.Add(down);
            SmartViewList.Children.Add(row);
        }
    }

    public void RefreshTodoListOptions()
    {
        if (_ready)
        {
            _ = LoadTodoListsAsync();
        }
    }

    private void OnICloudEvent(string name, JsonElement payload)
    {
        if (name is not ("sync_finished" or "sync_error" or "auth_changed"))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() => _ = LoadTodoListsAsync());
    }

    private async Task LoadTodoListsAsync()
    {
        if (_closing)
        {
            return;
        }

        if (_icloud is null)
        {
            DispatcherQueue.TryEnqueue(BuildTodoListOptions);
            return;
        }

        var version = Interlocked.Increment(ref _todoListLoadVersion);
        try
        {
            var auth = await _icloud.GetAuthStateAsync();
            var result = await _icloud.CallAsync("lists");
            if (_closing || version != _todoListLoadVersion || result is not JsonArray lists)
            {
                return;
            }

            var clone = (JsonArray)lists.DeepClone();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closing || version != _todoListLoadVersion)
                {
                    return;
                }

                _accountSignedOut = auth.SignedOut;
                _todoListsCanManage = _icloud.IsLocalDemo || (auth.Authenticated && !auth.SignedOut);
                _managedTodoLists = clone;
                _todoLists = OptionsFromLists(clone);
                UpdateAccountStatus();
                BuildTodoListOptions();
            });
        }
        catch (Exception exception)
        {
            if (!_closing && version == _todoListLoadVersion)
            {
                DispatcherQueue.TryEnqueue(() => TodoListStatusText.Text = "读取提醒列表失败：" + exception.Message);
            }
        }
    }

    private static IReadOnlyList<TodoListOption> OptionsFromLists(JsonArray lists)
    {
        var options = new List<TodoListOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var list in lists.OfType<JsonObject>())
        {
            if (list["is_group"]?.GetValue<bool>() == true)
            {
                continue;
            }

            var id = AppleTodoRepository.Text(list, "id");
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            var title = AppleTodoRepository.Text(list, "title");
            options.Add(new TodoListOption(id, title.Length == 0 ? "未命名列表" : title));
        }

        return options;
    }

    private void BuildTodoListOptions()
    {
        TodoListOptions.Children.Clear();
        var managed = _managedTodoLists.OfType<JsonObject>()
            .Where(list => list["is_group"]?.GetValue<bool>() != true)
            .Where(list => AppleTodoRepository.Text(list, "id").Length > 0)
            .ToList();
        if (managed.Count == 0 && _todoLists.Count == 0)
        {
            TodoListOptions.Children.Add(new TextBlock
            {
                Style = (Style)Root.Resources["HintText"],
                Text = "暂未读取到提醒列表。",
            });
            return;
        }

        var hidden = _settings.Current.HiddenTodoListIds ??= new List<string>();
        if (managed.Count > 0)
        {
            foreach (var list in managed)
            {
                var id = AppleTodoRepository.Text(list, "id");
                var title = AppleTodoRepository.Text(list, "title");
                if (title.Length == 0)
                {
                    title = "未命名列表";
                }

                var openCount = list["open_count"] is JsonValue value && value.TryGetValue<int>(out var count)
                    ? count
                    : 0;
                TodoListOptions.Children.Add(BuildTodoListRow(
                    id, title,
                    AppleTodoRepository.Text(list, "color_hex"),
                    AppleTodoRepository.Text(list, "color_key"),
                    openCount,
                    hidden.Contains(id, StringComparer.Ordinal)));
            }

            return;
        }

        foreach (var option in _todoLists)
        {
            TodoListOptions.Children.Add(BuildTodoListRow(
                option.Id, option.Title, null, null, 0,
                hidden.Contains(option.Id, StringComparer.Ordinal)));
        }
    }

    private FrameworkElement BuildTodoListRow(
        string id,
        string title,
        string? colorHex,
        string? colorKey,
        int openCount,
        bool visible)
    {
        var row = new Grid { ColumnSpacing = 8, MinHeight = 36 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var check = new CheckBox
        {
            IsChecked = visible,
            MinWidth = 0,
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(check, $"在主窗口显示 {title}");
        ToolTipService.SetToolTip(check, "在主窗口显示");
        check.Click += (_, _) => SetTodoListVisible(id, check.IsChecked == true);
        row.Children.Add(check);

        var dot = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = MainWindow.ParseAppleBrush(colorHex)
                ?? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 138, 138, 146)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dot, 1);
        row.Children.Add(dot);

        var label = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.Children.Add(new TextBlock
        {
            Text = title,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (openCount > 0)
        {
            label.Children.Add(new TextBlock
            {
                Text = $"{openCount} 项未完成",
                Style = (Style)Root.Resources["HintText"],
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        Grid.SetColumn(label, 2);
        row.Children.Add(label);

        if (_todoListsCanManage)
        {
            var rename = CreateListActionButton("\uE70F", "重命名列表", () => _ = RenameTodoListAsync(id, title));
            Grid.SetColumn(rename, 3);
            row.Children.Add(rename);

            var recolor = CreateListActionButton("\uE790", "更改列表颜色", () => _ = RecolorTodoListAsync(id, title, colorHex, colorKey));
            Grid.SetColumn(recolor, 4);
            row.Children.Add(recolor);

            var delete = CreateListActionButton("\uE74D", "删除列表", () => _ = DeleteTodoListAsync(id, title));
            Grid.SetColumn(delete, 5);
            row.Children.Add(delete);
        }

        return row;
    }

    private Button CreateListActionButton(string glyph, string name, Action action)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["LinkButtonStyle"],
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            if (!_todoListActionRunning)
            {
                action();
            }
        };
        return button;
    }

    private async void CreateTodoListButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_todoListsCanManage || _icloud is null || _todoListActionRunning)
        {
            return;
        }

        var box = new TextBox { PlaceholderText = "列表名称", MaxLength = 256 };
        var selected = ReminderListPalette.DefaultKey;
        var errorText = DialogErrorText();
        var content = new StackPanel { Spacing = 12, MinWidth = 320 };
        content.Children.Add(box);
        content.Children.Add(new TextBlock { Text = "颜色", Style = (Style)Root.Resources["HintText"] });
        content.Children.Add(BuildListColorPicker(() => selected, key => selected = key));
        content.Children.Add(errorText);

        var dialog = CreateDialog("新建列表", content, "创建", closeText: "取消");
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var title = box.Text.Trim();
            if (title.Length == 0)
            {
                ShowDialogError(errorText, "列表名称不能为空。");
                box.Focus(FocusState.Programmatic);
                return;
            }

            var color = selected;
            var error = await RunTodoListActionAsync("正在创建…", () =>
                _icloud!.CallAsync("create_list", new JsonObject { ["title"] = title, ["color"] = color }));
            if (error is not null)
            {
                ShowDialogError(errorText, error);
                return;
            }

            dialog.Hide();
            await ReloadTodoListsAfterChangeAsync($"已新建列表「{title}」");
        };
        await dialog.ShowAsync();
    }

    private async Task RenameTodoListAsync(string id, string currentTitle)
    {
        if (!_todoListsCanManage || _icloud is null || _todoListActionRunning)
        {
            return;
        }

        var box = new TextBox { Text = currentTitle, PlaceholderText = "列表名称", MaxLength = 256 };
        var errorText = DialogErrorText();
        var content = new StackPanel { Spacing = 10, MinWidth = 320 };
        content.Children.Add(box);
        content.Children.Add(errorText);

        var dialog = CreateDialog("重命名列表", content, "保存", closeText: "取消");
        dialog.Opened += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var title = box.Text.Trim();
            if (title.Length == 0)
            {
                ShowDialogError(errorText, "列表名称不能为空。");
                box.Focus(FocusState.Programmatic);
                return;
            }

            if (title == currentTitle)
            {
                dialog.Hide();
                return;
            }

            var error = await RunTodoListActionAsync("正在重命名…", () =>
                _icloud!.CallAsync("rename_list", new JsonObject { ["id"] = id, ["title"] = title }));
            if (error is not null)
            {
                ShowDialogError(errorText, error);
                return;
            }

            dialog.Hide();
            await ReloadTodoListsAfterChangeAsync($"已重命名为「{title}」");
        };
        await dialog.ShowAsync();
    }

    private async Task RecolorTodoListAsync(string id, string title, string? currentHex, string? currentColorKey)
    {
        if (!_todoListsCanManage || _icloud is null || _todoListActionRunning)
        {
            return;
        }

        var currentKey = ReminderListPalette.Find(currentColorKey)?.Key
            ?? ReminderListPalette.All
                .FirstOrDefault(color => string.Equals(color.Hex, currentHex, StringComparison.OrdinalIgnoreCase))?.Key
            ?? ReminderListPalette.DefaultKey;
        var selected = currentKey;
        var errorText = DialogErrorText();
        var content = new StackPanel { Spacing = 12, MinWidth = 320 };
        content.Children.Add(new TextBlock
        {
            Text = $"「{title}」",
            Style = (Style)Root.Resources["LabelText"],
        });
        content.Children.Add(BuildListColorPicker(() => selected, key => selected = key));
        content.Children.Add(errorText);

        var dialog = CreateDialog("列表颜色", content, "保存", closeText: "取消");
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (selected == currentKey)
            {
                dialog.Hide();
                return;
            }

            var color = selected;
            var error = await RunTodoListActionAsync("正在更改颜色…", () =>
                _icloud!.CallAsync("set_list_color", new JsonObject { ["id"] = id, ["color"] = color }));
            if (error is not null)
            {
                ShowDialogError(errorText, error);
                return;
            }

            dialog.Hide();
            var name = ReminderListPalette.Find(color)?.Name ?? color;
            await ReloadTodoListsAfterChangeAsync($"已将「{title}」改为{name}");
        };
        await dialog.ShowAsync();
    }

    private async Task DeleteTodoListAsync(string id, string title)
    {
        if (!_todoListsCanManage || _icloud is null || _todoListActionRunning)
        {
            return;
        }

        var total = _managedTodoLists.OfType<JsonObject>()
            .FirstOrDefault(list => AppleTodoRepository.Text(list, "id") == id)?["total_count"] is JsonValue countValue
                && countValue.TryGetValue<int>(out var count)
                ? count
                : 0;
        var message = total > 0
            ? $"将删除列表「{title}」及其中 {total} 条提醒事项。其他 Apple 设备上也会同步删除，且无法撤销。"
            : $"将删除列表「{title}」。其他 Apple 设备上也会同步删除，且无法撤销。";
        var errorText = DialogErrorText();
        var content = new StackPanel { Spacing = 10, MaxWidth = 400 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(errorText);

        var dialog = CreateDialog("删除提醒列表", content, "删除", closeText: "取消");
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var error = await RunTodoListActionAsync("正在删除…", () =>
                _icloud!.CallAsync("delete_list", new JsonObject { ["id"] = id }));
            if (error is not null)
            {
                ShowDialogError(errorText, error);
                return;
            }

            RemoveListFromLocalSettings(id);
            dialog.Hide();
            await ReloadTodoListsAfterChangeAsync($"已删除列表「{title}」");
        };
        await dialog.ShowAsync();
    }

    private FrameworkElement BuildListColorPicker(Func<string> getSelected, Action<string> select)
    {
        var panel = new StackPanel { Spacing = 8 };
        void Fill()
        {
            panel.Children.Clear();
            var selected = getSelected();
            foreach (var rowColors in ReminderListPalette.All.Chunk(6))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                foreach (var color in rowColors)
                {
                    var isSelected = string.Equals(color.Key, selected, StringComparison.Ordinal);
                    var dot = new Grid { Width = 26, Height = 26 };
                    dot.Children.Add(new Border
                    {
                        Width = 26,
                        Height = 26,
                        CornerRadius = new CornerRadius(13),
                        Background = MainWindow.ParseAppleBrush(color.Hex)
                            ?? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 138, 138, 146)),
                    });
                    if (isSelected)
                    {
                        dot.Children.Add(new FontIcon
                        {
                            Glyph = "\uE73E",
                            FontSize = 11,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                    }

                    var button = new Button
                    {
                        Width = 32,
                        Height = 32,
                        MinWidth = 0,
                        MinHeight = 0,
                        Padding = new Thickness(0),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(16),
                        Content = dot,
                    };
                    ToolTipService.SetToolTip(button, color.Name);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, color.Name);
                    button.Click += (_, _) =>
                    {
                        select(color.Key);
                        Fill();
                    };
                    row.Children.Add(button);
                }

                panel.Children.Add(row);
            }
        }

        Fill();
        return panel;
    }

    private async Task<string?> RunTodoListActionAsync(string busyText, Func<Task> action)
    {
        if (_todoListActionRunning)
        {
            return "另一个列表操作正在进行，请稍候。";
        }

        _todoListActionRunning = true;
        CreateTodoListButton.IsEnabled = false;
        TodoListBusyRing.Visibility = Visibility.Visible;
        TodoListBusyRing.IsActive = true;
        TodoListStatusText.Text = busyText;
        try
        {
            await action();
            return null;
        }
        catch (Exception exception)
        {
            TodoListStatusText.Text = "操作失败：" + exception.Message;
            return exception.Message;
        }
        finally
        {
            _todoListActionRunning = false;
            CreateTodoListButton.IsEnabled = _todoListsCanManage;
            TodoListBusyRing.IsActive = false;
            TodoListBusyRing.Visibility = Visibility.Collapsed;
        }
    }

    private async Task ReloadTodoListsAfterChangeAsync(string successMessage)
    {
        await LoadTodoListsAsync();
        _todoListsChanged?.Invoke();
        TodoListStatusText.Text = successMessage;
    }

    private void RemoveListFromLocalSettings(string listId)
    {
        _settings.Current.HiddenTodoListIds?.RemoveAll(id => string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Current.CollapsedTodoListIds?.RemoveAll(id => string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Current.TodoTabOrder?.RemoveAll(id => string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Current.CalendarHiddenTodoListIds?.RemoveAll(id => string.Equals(id, listId, StringComparison.Ordinal));
        _settings.Save();
    }

    private static TextBlock DialogErrorText() => new()
    {
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 214, 64, 69)),
    };

    private static void ShowDialogError(TextBlock text, string message)
    {
        text.Text = message;
        text.Visibility = Visibility.Visible;
    }

    private void SetTodoListVisible(string listId, bool visible)
    {
        if (!_ready || listId.Length == 0)
        {
            return;
        }

        var hidden = _settings.Current.HiddenTodoListIds ??= new List<string>();
        hidden.RemoveAll(string.IsNullOrEmpty);
        if (visible)
        {
            hidden.RemoveAll(id => string.Equals(id, listId, StringComparison.Ordinal));
        }
        else if (!hidden.Contains(listId, StringComparer.Ordinal))
        {
            hidden.Add(listId);
        }

        _settings.Save();
        _settingsChanged();
    }

    private static Button CreateArrowButton(string glyph, bool enabled, string name)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["LinkButtonStyle"],
            Content = new FontIcon { Glyph = glyph, FontSize = 9 },
            Width = 26,
            Height = 26,
            MinWidth = 0,
            Padding = new Thickness(0),
            IsEnabled = enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    private void MoveSmartView(int index, int delta)
    {
        var views = _settings.Current.SmartViews;
        var target = index + delta;
        if (index < 0 || index >= views.Count || target < 0 || target >= views.Count)
        {
            return;
        }

        (views[index], views[target]) = (views[target], views[index]);
        SaveSmartViews();
        BuildSmartViewList();
    }

    private void SaveSmartViews()
    {
        _settings.Save();
        _settingsChanged();
    }

    // 配置里缺的视图补到末尾；未知值丢掉，避免以后改枚举时读出怪数据。
    private void NormalizeSmartViews()
    {
        var views = _settings.Current.SmartViews ??= SmartViewSetting.CreateDefault();
        views.RemoveAll(setting => !Enum.IsDefined(typeof(SmartView), setting.View));

        foreach (var view in SmartViewInfo.All)
        {
            if (views.All(setting => setting.View != (int)view))
            {
                views.Add(new SmartViewSetting { View = (int)view, Enabled = true });
            }
        }
    }

    private void LeadBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        var index = Math.Clamp(LeadBox.SelectedIndex, 0, LeadOptions.Length - 1);
        _settings.Current.ReminderLeadMinutes = LeadOptions[index];
        _settings.Save();
        _settingsChanged();
    }

    private void HotkeyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.GlobalHotkeyMode = Math.Clamp(HotkeyBox.SelectedIndex, 0, 3);
        _settings.Save();
        _settingsChanged();
    }

    private void QuickAddHotkeyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.QuickAddHotkeyMode = Math.Clamp(QuickAddHotkeyBox.SelectedIndex, 0, 3);
        _settings.Save();
        _settingsChanged();
    }

    private void DeleteModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        _settings.Current.ConfirmBeforeDelete = DeleteModeBox.SelectedIndex == 1;
        UndoToastSecondsRow.Visibility = _settings.Current.ConfirmBeforeDelete
            ? Visibility.Collapsed
            : Visibility.Visible;
        _settings.Save();
        _settingsChanged();
    }

    private void UndoToastSecondsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_ready || double.IsNaN(args.NewValue))
        {
            return;
        }

        _settings.Current.UndoToastSeconds = Math.Clamp((int)Math.Round(args.NewValue), 2, 30);
        _settings.Save();
        _settingsChanged();
    }

    /// <summary>设置页里的弹框统一走这里：主题、配色、亚克力底一次配好，别每处各写一份。</summary>
    private ContentDialog CreateDialog(
        string title,
        object content,
        string primaryText = "",
        string closeText = "关闭",
        string secondaryText = "")
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = title,
            Content = content,
            PrimaryButtonText = primaryText,
            CloseButtonText = closeText,
            DefaultButton = primaryText.Length > 0 ? ContentDialogButton.Primary : ContentDialogButton.Close,
        };

        if (secondaryText.Length > 0)
        {
            dialog.SecondaryButtonText = secondaryText;
        }

        return DialogTheme.Apply(dialog, Root, (ThemeMode)_settings.Current.ThemeMode, _settings.Current.WindowTintMode);
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "正在检查…";
        try
        {
            var result = await UpdateService.CheckAsync(AppInfo.Version);
            if (!result.Succeeded)
            {
                UpdateStatusText.Text = "检查失败，请确认网络后重试";
                return;
            }

            if (!result.HasUpdate || result.Version is not { } version)
            {
                UpdateStatusText.Text = $"已是最新版本（{AppInfo.DisplayVersion}）";
                return;
            }

            _settings.Current.LastUpdateCheckDate = DateTime.Now.ToString("yyyy-MM-dd");
            _settings.Save();
            UpdateStatusText.Text = $"发现新版本 {version}。";
            await OfferUpdateAsync(version, result.Url);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 发现新版本后的出口。安装版静默覆盖安装；绿色版下载压缩包后原地解压重启。
    /// 两条路都是「点一下就不用管」，只有下载失败才退回打开下载页。
    /// </summary>
    private async Task OfferUpdateAsync(string version, string? pageUrl)
    {
        var dialog = CreateDialog(
            $"发现新版本 {version}",
            new TextBlock
            {
                Text = "现在下载并安装吗？安装过程中应用会自动关闭，完成后自动重新打开。",
                TextWrapping = TextWrapping.Wrap,
            },
            "立即更新",
            closeText: "稍后");

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await DownloadAndInstallAsync(version, pageUrl);
    }

    private async Task DownloadAndInstallAsync(string version, string? pageUrl)
    {
        CheckUpdateButton.IsEnabled = false;

        // 安装版能静默覆盖安装；绿色版没有安装程序可覆盖，改下载压缩包原地解压。
        var installed = UpdateInstaller.IsInstalledCopy();
        var progress = new Progress<double>(value =>
            UpdateStatusText.Text = $"正在下载更新… {value * 100:0}%");

        var payload = installed
            ? await UpdateService.DownloadSetupAsync(version, progress)
            : await UpdateService.DownloadPortableAsync(version, progress);

        if (payload is null)
        {
            UpdateStatusText.Text = "下载失败，可稍后重试或前往下载页手动更新。";
            CheckUpdateButton.IsEnabled = true;
            if (pageUrl is not null && Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri))
            {
                var confirm = new ContentDialog
                {
                    XamlRoot = Content.XamlRoot,
                    Title = "更新下载失败",
                    Content = $"未能自动下载 v{version}，是否前往发布页手动下载？",
                    PrimaryButtonText = "前往网页",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
                };
                if (await confirm.ShowAsync() == ContentDialogResult.Primary)
                {
                    await Windows.System.Launcher.LaunchUriAsync(uri);
                }
            }

            return;
        }

        UpdateStatusText.Text = "下载完成，正在校验…";
        var fileName = installed
            ? UpdateService.SetupFileName(version)
            : UpdateService.PortableFileName(version);
        var (verified, verifyMessage) = await UpdateService.VerifyDownloadAsync(payload, version, fileName);
        if (!verified)
        {
            UpdateStatusText.Text = verifyMessage;
            CheckUpdateButton.IsEnabled = true;
            return;
        }

        UpdateStatusText.Text = "下载完成，正在更新…应用即将重启。";
        _settings.Current.PendingUpdateVersion = string.Empty;
        _settings.Save();

        if (!installed)
        {
            // 绿色版：先拉起等着我们退出的更新脚本，再自行退出；脚本解压完会把应用重新打开。
            if (!UpdateInstaller.TryLaunchPortableUpdate(
                    payload,
                    AppContext.BaseDirectory,
                    Environment.ProcessPath ?? string.Empty))
            {
                UpdateStatusText.Text = "无法启动更新程序，请到 GitHub 下载页手动更新。";
                CheckUpdateButton.IsEnabled = true;
                return;
            }

            _settingsChangedForExit?.Invoke();
            return;
        }

        // 安装程序会自己等我们退出，所以先把它拉起来，确认起来了再退出。
        if (!UpdateInstaller.TryLaunchInstaller(payload))
        {
            UpdateStatusText.Text = "无法启动安装程序，请到 GitHub 下载页手动更新。";
            CheckUpdateButton.IsEnabled = true;
            return;
        }

        _settingsChangedForExit?.Invoke();
    }

    private static readonly int[] RefreshOptions = { 0, 5, 15, 30, 60 };

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _calendarFontDebounce;

    private void CalendarFontSizeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        var size = Math.Round(Math.Clamp(e.NewValue, 8.0, 16.0), 1);
        if (CalendarFontSizeText is not null)
        {
            CalendarFontSizeText.Text = $"{size:0.#}";
        }

        if (!_calendarReady)
        {
            return;
        }

        _settings.Current.CalendarFontSize = size;

        // 防抖 160ms 再落盘与重绘日历，避免拖动滑块时每步都重建整页导致卡顿。
        _calendarFontDebounce ??= DispatcherQueue.CreateTimer();
        _calendarFontDebounce.Stop();
        _calendarFontDebounce.Interval = TimeSpan.FromMilliseconds(160);
        _calendarFontDebounce.IsRepeating = false;
        _calendarFontDebounce.Tick -= CalendarFontDebounce_Tick;
        _calendarFontDebounce.Tick += CalendarFontDebounce_Tick;
        _calendarFontDebounce.Start();
    }

    private void CalendarFontDebounce_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        _settings.Save();
        _settingsChanged();
    }

    // ---- 地点搜索数据源 ------------------------------------------------------

    private bool _placeReady;

    private void LoadPlaceSettings()
    {
        _placeReady = false;
        CalendarOpenOnStartupToggle.IsOn = _settings.Current.CalendarOpenOnStartup;
        CalendarScrollMonthHintBox.SelectedIndex = Math.Clamp(_settings.Current.CalendarScrollMonthHintMode, 0, 2);
        CalendarFirstDayBox.SelectedIndex = _settings.Current.CalendarFirstDayOfWeek == (int)DayOfWeek.Sunday ? 0 : 1;
        LoadDefaultCalendarChoices();
        PlaceSourceBox.SelectedIndex = Math.Clamp(_settings.Current.PlaceSearchProvider, 0, 3);
        PlaceAmapKeyBox.Text = _settings.Current.PlaceSearchAmapKey;
        UpdatePlaceSourceVisibility();
        PlaceTestResult.Text = string.Empty;
        _placeReady = true;
    }

    private void CalendarFirstDay_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_placeReady)
        {
            return;
        }

        _settings.Current.CalendarFirstDayOfWeek = CalendarFirstDayBox.SelectedIndex == 0
            ? (int)DayOfWeek.Sunday
            : (int)DayOfWeek.Monday;
        _settings.Save();
        _settingsChanged();
    }

    private List<CalendarSource> _defaultCalendarChoices = new();

    /// <summary>填充「默认日历」下拉：只列可见日历；无来源时放一项「不使用」。</summary>
    private void LoadDefaultCalendarChoices()
    {
        DefaultCalendarBox.Items.Clear();
        _defaultCalendarChoices = _calendarSync?.Repository.GetSources()
            .Where(s => s.IsVisible && !CalendarRepository.IsLocalHref(s.Href))
            .ToList() ?? new List<CalendarSource>();

        foreach (var source in _defaultCalendarChoices)
        {
            DefaultCalendarBox.Items.Add(source.DisplayName);
        }

        var saved = _settings.Current.DefaultCalendarHref;
        var index = _defaultCalendarChoices.FindIndex(s =>
            string.Equals(s.Href, saved, StringComparison.OrdinalIgnoreCase));
        DefaultCalendarBox.SelectedIndex = index >= 0 ? index : (_defaultCalendarChoices.Count > 0 ? 0 : -1);
    }

    private void DefaultCalendar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_placeReady)
        {
            return;
        }

        var index = DefaultCalendarBox.SelectedIndex;
        _settings.Current.DefaultCalendarHref =
            index >= 0 && index < _defaultCalendarChoices.Count ? _defaultCalendarChoices[index].Href : string.Empty;
        _settings.Save();
    }

    private void CalendarOpenOnStartup_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_placeReady)
        {
            return;
        }

        _settings.Current.CalendarOpenOnStartup = CalendarOpenOnStartupToggle.IsOn;
        _settings.Save();
    }

    private void CalendarScrollMonthHint_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_placeReady)
        {
            return;
        }

        _settings.Current.CalendarScrollMonthHintMode = Math.Clamp(CalendarScrollMonthHintBox.SelectedIndex, 0, 2);
        _settings.Save();
        _settingsChanged();
    }

    private void UpdatePlaceSourceVisibility()
    {
        PlaceAmapPanel.Visibility = PlaceSourceBox.SelectedIndex == (int)PlaceSource.Amap
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyPlaceSourceSettings()
    {
        _settings.Current.PlaceSearchProvider = Math.Clamp(PlaceSourceBox.SelectedIndex, 0, 3);
        _settings.Current.PlaceSearchAmapKey = PlaceAmapKeyBox.Text.Trim();
        _settings.Save();
        PlaceSearchService.Configure(_settings.Current.PlaceSearchProvider, _settings.Current.PlaceSearchAmapKey);
    }

    private void PlaceSourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePlaceSourceVisibility();
        if (!_placeReady)
        {
            return;
        }

        ApplyPlaceSourceSettings();
        PlaceTestResult.Text = string.Empty;
    }

    private void PlaceAmapKeyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_placeReady)
        {
            return;
        }

        ApplyPlaceSourceSettings();
    }

    private async void PlaceTest_Click(object sender, RoutedEventArgs e)
    {
        if (!_placeReady)
        {
            return;
        }

        ApplyPlaceSourceSettings();
        PlaceTestButton.IsEnabled = false;
        var original = PlaceTestButton.Content;
        PlaceTestButton.Content = "测试中…";
        PlaceTestResult.Text = "正在连接…";
        try
        {
            var result = await PlaceSearchService.TestAsync(
                Math.Clamp(PlaceSourceBox.SelectedIndex, 0, 3), PlaceAmapKeyBox.Text);
            PlaceTestResult.Text = result.Success ? $"✓ {result.Message}" : $"⚠ {result.Message}";
        }
        finally
        {
            PlaceTestButton.Content = original;
            PlaceTestButton.IsEnabled = true;
        }
    }

    private async void OpenAmapConsole_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(
                new Uri("https://console.amap.com/dev/key/app"));
        }
        catch
        {
            // 打不开浏览器就算了，用户可以自己搜「高德开放平台」
        }
    }

    private void LoadCalendarSettings()
    {
        if (_calendarSync is null)
        {
            return;
        }

        _calendarReady = false;
        var fontSize = Math.Clamp(_settings.Current.CalendarFontSize, 8.0, 16.0);
        CalendarFontSizeSlider.Value = fontSize;
        CalendarFontSizeText.Text = $"{fontSize:0.#}";
        var refreshIndex = Math.Max(0, Array.IndexOf(RefreshOptions, _settings.Current.CalendarRefreshMinutes));
        CalendarRefreshBox.SelectedIndex = refreshIndex;
        RebuildCalendarSources();
        UpdateSyncStatusText();
        _calendarReady = true;
    }

    /// <summary>「最近同步时间 + 待补传条数 + 失败原因」，让用户能看出是否还有东西没上云。</summary>
    private void UpdateSyncStatusText()
    {
        if (_calendarSync is null || SyncStatusText is null)
        {
            return;
        }

        var pending = _calendarSync.PendingCount;
        var synced = _calendarSync.LastSyncedAt;
        var failure = _calendarSync.LastFailure;

        var headline = synced is null ? "尚未同步" : $"上次同步 {synced:HH:mm}";
        if (failure is not null)
        {
            // 失败原因放在按钮旁边这一行，而不是页面顶部的状态卡：用户点完就在这儿找结果。
            _syncStatusBrush ??= SyncStatusText.Foreground;
            SyncStatusText.Text = $"{headline}，之后同步失败：{failure.Message}";
            SyncStatusText.Foreground = (Brush)Application.Current.Resources["OverdueBrush"];
        }
        else
        {
            if (_syncStatusBrush is not null)
            {
                SyncStatusText.Foreground = _syncStatusBrush;
            }

            SyncStatusText.Text = pending > 0 ? $"{headline}，{pending} 项待上传" : headline;
        }
    }

    /// <summary>状态行恢复正常颜色时要用回的那支画刷（失败时会临时改成警示色）。</summary>
    private Brush? _syncStatusBrush;

    /// <summary>后台同步有结果（成功或失败）时，把这一页的同步状态刷新一遍。</summary>
    private void OnCalendarSyncStatusChanged(object? sender, EventArgs e)
    {
        if (_closing)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing)
            {
                return;
            }

            UpdateSyncStatusText();
            RebuildCalendarSources();
        });
    }

    private void UpdateAccountStatus()
    {
        var connected = !_accountSignedOut && !string.IsNullOrWhiteSpace(_icloud?.AppleId);
        AccountStatusText.Text = _accountSignedOut
            ? "已退出登录"
            : connected
                ? $"已连接 {AccountMask.Apply(_icloud!.AppleId)}"
                : "未连接 iCloud 账号";
        AccountStatusDot.Fill = (Brush)Application.Current.Resources[
            connected ? "AccentBrush" : "TextMutedBrush"];
        CreateTodoListButton.IsEnabled = _todoListsCanManage && !_todoListActionRunning;
        UpdateAccountButtons();
    }

    private void UpdateAccountButtons()
    {
        var busy = _accountActionRunning;
        SwitchAccountButton.IsEnabled = !busy && _icloud is not null;
        SignOutButton.IsEnabled = !busy && !_accountSignedOut && _icloud is not null &&
            !string.IsNullOrWhiteSpace(_icloud.AppleId);
    }

    private void OpenOnboarding_Click(object sender, RoutedEventArgs e)
    {
        if (_icloud is null || _reopenedOnboarding is not null)
        {
            return;
        }

        var onboarding = new OnboardingWindow(_settings, _icloud);
        _reopenedOnboarding = onboarding;
        onboarding.Finished += () =>
        {
            onboarding.Close();
        };
        onboarding.Cancelled += () =>
        {
            onboarding.Close();
        };
        onboarding.Closed += (_, _) =>
        {
            _reopenedOnboarding = null;
            ThemeBox.SelectedIndex = _settings.Current.ThemeMode;
            Root.RequestedTheme = Appearance.ToElementTheme((ThemeMode)_settings.Current.ThemeMode);
            ThemePalette.ApplyTextControlPalette(Root.Resources);
            _settingsChanged?.Invoke();
        };
        onboarding.Activate();
    }

    private async void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_icloud is null || _accountActionRunning)
        {
            return;
        }

        var dialog = CreateDialog(
            "切换 iCloud 账号",
            "当前账号会退出登录，应用将重新启动并打开 iCloud 登录页。确认切换？",
            "切换并重新登录",
            closeText: "取消");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await SignOutAndRunAsync("正在切换账号…", purge: true, _switchAccount);
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (_icloud is null || _accountActionRunning)
        {
            return;
        }

        var dialog = CreateDialog(
            "退出 iCloud 账号",
            "退出后应用会关闭，下次启动时需要重新登录 iCloud。本机已有的提醒事项和日历会保留。",
            "退出账号",
            closeText: "取消");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await SignOutAndRunAsync("正在退出账号…", purge: false, _settingsChangedForExit);
    }

    private async Task SignOutAndRunAsync(string status, bool purge, Action? after)
    {
        _accountActionRunning = true;
        AccountStatusText.Text = status;
        UpdateAccountButtons();
        try
        {
            await _icloud!.SignOutAsync(purge);
            _accountSignedOut = true;
            AccountStatusText.Text = "已退出登录";
            after?.Invoke();
        }
        catch (Exception exception)
        {
            _accountActionRunning = false;
            UpdateAccountStatus();
            AccountStatusText.Text = $"退出失败：{exception.Message}";
        }
    }

    private void RebuildCalendarSources()
    {
        CalendarSourceList.Children.Clear();
        if (_calendarSync is null)
        {
            return;
        }

        var sources = _calendarSync.Repository.GetSources()
            .Where(source => !CalendarRepository.IsLocalHref(source.Href))
            .ToList();
        if (sources.Count == 0)
        {
            CalendarSourceList.Children.Add(new TextBlock
            {
                Text = "正在读取 iCloud 日历。若尚未登录，请先完成 iCloud 登录。",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextMutedBrush"],
            });
            return;
        }

        foreach (var source in sources)
        {
            var check = new CheckBox
            {
                Content = source.DisplayName,
                IsChecked = source.IsVisible,
                Tag = source.Href,
                MinWidth = 0,
            };
            check.Click += (_, _) =>
            {
                // 这一处改动由本页自己维护勾选状态，不必再整体重建一次（会打断点击）。
                _rebuildingSources = true;
                try
                {
                    _calendarSync.Repository.SetSourceVisible(source.Href, check.IsChecked == true);
                }
                finally
                {
                    _rebuildingSources = false;
                }
            };

            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(check);

            var delete = new Button
            {
                Style = (Style)Application.Current.Resources["LinkButtonStyle"],
                Content = new FontIcon { Glyph = "", FontSize = 10 },
                Width = 28,
                Height = 28,
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Tag = source,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, "删除日历");
            delete.Click += (_, _) => _ = DeleteSourceAsync((CalendarSource)delete.Tag);
            Grid.SetColumn(delete, 1);
            row.Children.Add(delete);

            CalendarSourceList.Children.Add(row);
        }
    }

    /// <summary>只从本机移除显示，绝不在服务器上删除整个 iCloud 日历。</summary>
    private async Task DeleteSourceAsync(CalendarSource source)
    {
        if (_calendarSync is null)
        {
            return;
        }

        var dialog = CreateDialog(
            "从本机移除日历",
            $"「{source.DisplayName}」只会从本机移除，iCloud 上的日历和日程不受影响。",
            "移除",
            closeText: "取消");

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        _calendarSync.Repository.DeleteSource(source.Href);
        RebuildCalendarSources();
        _settingsChanged();
    }

    private async void CalendarSyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (_calendarSync is null)
        {
            return;
        }

        if (!_calendarSync.IsConfigured)
        {
            var missing = CreateDialog(
                "还没有连接 iCloud",
                "请先在「设置 › 通用 › 连接信息」中登录 iCloud 账号。");
            if (await missing.ShowAsync() != ContentDialogResult.None)
            {
                BeginRelogin();
            }

            return;
        }

        SyncNowButton.IsEnabled = false;
        try
        {
            var now = DateTime.Today;
            var (from, to) = CalendarSyncService.DefaultSyncWindow(DateTime.Today);
            var result = await _calendarSync.SyncAsync(from, to);
            RebuildCalendarSources();
            UpdateSyncStatusText();
            _settingsChanged();

            // 先把这一页刷成失败的样子再弹框：关掉弹框后按钮旁边那行还留着原因。
            if (!result.Succeeded)
            {
                await ShowSyncFailureAsync(result.Message);
            }
        }
        finally
        {
            SyncNowButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 手动同步失败的说明。密码类错误直接给「重新输入密码」——只说一句「密码不对」而不给入口，
    /// 用户还得自己回去找账号表单。
    /// </summary>
    private async Task ShowSyncFailureAsync(string message)
    {
        var needsPassword = _calendarSync?.LastFailure?.NeedsUserAction == true;
        var content = needsPassword
            ? $"{message}\n\n日程仍保存在本机。在「设置 › 通用 › 连接信息」里重新登录 iCloud 后，未同步的改动会自动补上。"
            : message;
        var dialog = CreateDialog("同步失败", content,
            primaryText: needsPassword ? "查看连接信息" : string.Empty,
            closeText: needsPassword ? "关闭" : "知道了");
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            BeginRelogin();
        }
    }

    /// <summary>
    /// 跳到「通用 › 连接信息」：同步失败弹框里的「查看连接信息」以及托盘上的提示都走这里。
    /// </summary>
    public void BeginRelogin()
    {
        NavGeneral.IsChecked = true;
        UpdateAccountStatus();
        AccountStatusText.Text = "iCloud 登录已失效，请切换账号或退出后重新登录。";
        UpdateSyncStatusText();
        DispatcherQueue.TryEnqueue(() => AccountCard.StartBringIntoView());
    }

    private void CalendarRefreshBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_calendarReady)
        {
            return;
        }

        var index = Math.Clamp(CalendarRefreshBox.SelectedIndex, 0, RefreshOptions.Length - 1);
        _settings.Current.CalendarRefreshMinutes = RefreshOptions[index];
        _settings.Save();
        _settingsChanged();
    }

    // ---- AI / CLI 集成页 -----------------------------------------------------

    private string? _resolvedCliPath;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _aiCopyResetTimer;

    private void InitAiPage()
    {
        _resolvedCliPath = ResolveCliPath();
        AiCliStatusText.Text = _resolvedCliPath is not null
            ? $"已就绪：{_resolvedCliPath}"
            : "未找到 td.exe（安装正式版后会自动加入 PATH）。";
        CopyCliPathButton.IsEnabled = _resolvedCliPath is not null;
        AiPromptBox.Text = BuildAgentSkillPrompt(_resolvedCliPath);
    }

    private static string? ResolveCliPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            System.IO.Path.Combine(baseDir, "cli", "td.exe"),
            System.IO.Path.Combine(baseDir, "td.exe"),
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return System.IO.Path.GetFullPath(path);
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = System.IO.Path.Combine(dir, "td.exe");
                if (File.Exists(candidate))
                {
                    return System.IO.Path.GetFullPath(candidate);
                }
            }
            catch
            {
                // 忽略 PATH 中的非法片段
            }
        }

        return null;
    }

    private static string BuildAgentSkillPrompt(string? cliPath)
    {
        var cmdHint = cliPath is not null
            ? $"命令行工具路径：`{cliPath}`（若已加入 PATH 可直接执行 `td`）。"
            : "命令行工具名：`td`（位于 ToDooo 安装目录的 `cli\\td.exe`）。";

        var skillPath = System.IO.Path.Combine(AppContext.BaseDirectory, "skills", "todooo", "SKILL.md");
        var skillContent = File.Exists(skillPath)
            ? File.ReadAllText(skillPath).Trim()
            : null;

        if (skillContent is not null)
        {
            return $"""
                请帮我安装 ToDooo 的官方本地 Skill（`todooo`）。不要自行改写命令和参数格式，直接按以下内容原样写入。

                {cmdHint}

                步骤：
                1. 在你的 Skills 目录中创建 `todooo/SKILL.md`，将下方代码块里的内容原样保存。
                2. 执行一次 `td status --json`（如不在 PATH 请使用上面的完整路径）验证连通性，并告诉我 Skill 安装路径和当前待办概况。

                ````markdown
                {skillContent}
                ````
                """;
        }

        return $"""
            请帮我安装一个名为 `todooo` 的本地 Skill，用于通过命令行管理我电脑上的 ToDooo 待办和日历。

            {cmdHint}

            请先执行 `td schema --json` 获取所有命令、参数、时间格式和退出码约定，然后在你的 Skills 目录中创建 `todooo/SKILL.md`，最后执行 `td status --json` 验证连通性。
            """;
    }

    private void CopyAiPrompt_Click(object sender, RoutedEventArgs e)
    {
        CopyTextToClipboard(AiPromptBox.Text);
        FlashButtonLabel(CopyAiPromptButton, "已复制 ✓", "复制提示词");
    }

    private void CopyCliPath_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_resolvedCliPath))
        {
            return;
        }

        CopyTextToClipboard(_resolvedCliPath);
        FlashButtonLabel(CopyCliPathButton, "已复制 ✓", "复制路径");
    }

    private void CopySkillInstall_Click(object sender, RoutedEventArgs e)
    {
        CopyTextToClipboard("npx skills add yeyt97/ToDooo2");
        FlashButtonLabel(CopySkillInstallButton, "已复制 ✓", "复制命令");
    }

    private static void CopyTextToClipboard(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }

    private void FlashButtonLabel(Button button, string temporary, string original)
    {
        button.Content = temporary;
        _aiCopyResetTimer?.Stop();
        _aiCopyResetTimer = DispatcherQueue.CreateTimer();
        _aiCopyResetTimer.Interval = TimeSpan.FromSeconds(2);
        _aiCopyResetTimer.IsRepeating = false;
        _aiCopyResetTimer.Tick += (_, _) =>
        {
            CopyAiPromptButton.Content = "复制提示词";
            CopyCliPathButton.Content = "复制路径";
            CopySkillInstallButton.Content = "复制命令";
        };
        _aiCopyResetTimer.Start();
    }

    private void DoneButton_Click(object sender, RoutedEventArgs e) => CloseWindow();
    private void CancelAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseWindow();
    }

    private void CloseWindow()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        // 和编辑弹窗一致：先隐藏再关，避免关窗瞬间黑一帧。
        _appWindow.Hide();
        DispatcherQueue.TryEnqueue(Close);
    }
}
