using System.IO;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ToDooo.Interop;
using ToDooo.Services;
using ToDooo.Services.ICloud;
using Windows.Graphics;
using Windows.UI;

namespace ToDooo.Views;

/// <summary>
/// 首次启动向导：欢迎 → 外观 → iCloud 登录。只出现一次，完成状态写入设置。
/// 登录页直接嵌在第三步，不再另弹浏览器窗口。
/// </summary>
public sealed partial class OnboardingWindow : Window
{
    private static readonly (string Name, string Hex)[] AccentPresets =
    {
        ("钴蓝", "#4D8FE3"),
        ("紫罗兰", "#8B6CE8"),
        ("青绿", "#2AA8A8"),
        ("翠绿", "#3BA55D"),
        ("琥珀", "#E88B3A"),
        ("玫红", "#E35D8B"),
    };

    private readonly SettingsService _settings;
    private readonly ICloudRemindersService _service;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Dictionary<string, Border> _accentRings = new(StringComparer.OrdinalIgnoreCase);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _appearanceSaveTimer;
    private int _step;
    private int _themeMode;
    private string _accentHex;
    private bool _appearanceReady;
    private bool _signedIn;
    private string _account = string.Empty;
    private bool _completed;
    private bool _loginPending;
    private bool _closed;
    private ICloudLoginView? _loginView;

    public event Action? Finished;
    public event Action? Cancelled;

    public OnboardingWindow(SettingsService settings, ICloudRemindersService service)
    {
        _settings = settings;
        _service = service;
        _signedIn = !string.IsNullOrWhiteSpace(service.AppleId);
        _account = service.AppleId ?? string.Empty;
        _themeMode = Math.Clamp(settings.Current.ThemeMode, 0, 2);
        _accentHex = (settings.Current.CustomAccentColor ?? string.Empty).Trim();
        InitializeComponent();

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));
        ConfigureWindow();
        BuildAccentSwatches();
        InitializeAppearanceControls();
        ApplyPreviewTheme();
        ShowStep(0);
        _ = RefreshAccountStateAsync();

        Closed += (_, _) =>
        {
            _closed = true;
            _appearanceSaveTimer?.Stop();
            if (_appearanceReady)
            {
                SaveAppearance();
            }
            _loginView?.Stop();
            if (!_completed)
            {
                Cancelled?.Invoke();
            }
        };
    }

    /// <summary>后台恢复会话完成后刷新登录步骤；不打断用户正在看的前两步。</summary>
    public void SetAccountState(bool signedIn, string account)
    {
        _signedIn = signedIn;
        _account = account?.Trim() ?? string.Empty;
        UpdateAccountPanel();
        UpdateNavigation();
    }

    private async Task RefreshAccountStateAsync()
    {
        try
        {
            var state = await _service.GetAuthStateAsync();
            void ApplyState()
            {
                if (!_closed)
                {
                    SetAccountState(state.Authenticated && !state.SignedOut, state.AppleId);
                }
            }

            if (DispatcherQueue.HasThreadAccess)
            {
                ApplyState();
            }
            else
            {
                DispatcherQueue.TryEnqueue(ApplyState);
            }
        }
        catch
        {
            // 读取失败时保留当前状态，登录步骤仍可手动登录
        }
    }

    /// <summary>宿主已经创建主窗口，此时关闭向导不会再触发取消回调。</summary>
    public void CloseAfterLogin()
    {
        _completed = true;
        Close();
    }

    private void ConfigureWindow()
    {
        _appWindow.Title = "设置 ToDooo2";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        SystemBackdrop = new DesktopAcrylicBackdrop();

        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = true;
        }

        var round = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(
            _hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        var noBorder = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(
            _hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icon))
        {
            _appWindow.SetIcon(icon);
        }

        var scale = Math.Max(1.0, NativeMethods.GetDpiForWindow(_hwnd) / 96.0);
        var work = DisplayArea.GetFromWindowId(
            _appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)Math.Round(980 * scale), Math.Max(360, work.Width - 48));
        var height = Math.Min((int)Math.Round(666 * scale), Math.Max(360, work.Height - 48));
        _appWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2,
            width,
            height));
    }

    private void ApplyPreviewTheme()
    {
        var mode = (ThemeMode)_themeMode;
        Root.RequestedTheme = Appearance.ToElementTheme(mode);
        var dark = Appearance.IsDark(mode);
        ThemePalette.Apply(
            dark,
            _settings.Current.WindowOpacity,
            (Appearance.TintMode)Math.Clamp(
                _settings.Current.WindowTintMode, 0, Appearance.TintCount - 1),
            _settings.Current.CustomTintColor);
        App.ApplyAccentColor(_accentHex);
        ApplyCaptionColors(dark);
        UpdateThemeCards();
        UpdateAccentSelection();
    }

    private void InitializeAppearanceControls()
    {
        _appearanceReady = false;
        var transparency = Math.Clamp(1.0 - _settings.Current.WindowOpacity, 0.0, 0.9);
        OpacitySlider.Value = transparency;
        OpacityValue.Text = $"{Math.Round(transparency * 100)}%";
        AutoHideToggle.IsOn = _settings.Current.AutoHide;
        BuildTintSwatches();
        _appearanceReady = true;
    }

    private void BuildTintSwatches()
    {
        TintPanel.Children.Clear();
        var hasCustom = _settings.Current.CustomTintColor is { Length: > 0 };
        var selected = hasCustom
            ? -1
            : Math.Clamp(_settings.Current.WindowTintMode, 0, Appearance.TintCount - 1);

        for (var i = 0; i < Appearance.TintCount; i++)
        {
            var index = i;
            var (darkTint, _) = Appearance.TintColors((Appearance.TintMode)i, dark: true);
            var (lightTint, _) = Appearance.TintColors((Appearance.TintMode)i, dark: false);
            var button = CreateTintButton(
                CreateSplitTintDot(darkTint, lightTint),
                Appearance.TintNames[i],
                selected: index == selected);
            button.Tag = index;
            button.Click += TintButton_Click;
            TintPanel.Children.Add(button);
        }

        UIElement customContent;
        if (hasCustom &&
            Appearance.CustomTintColors(_settings.Current.CustomTintColor, dark: true) is { } customDark &&
            Appearance.CustomTintColors(_settings.Current.CustomTintColor, dark: false) is { } customLight)
        {
            customContent = CreateSplitTintDot(customDark.Tint, customLight.Tint);
        }
        else
        {
            customContent = new FontIcon
            {
                Glyph = "\uE790",
                FontSize = 14,
                Foreground = ThemeBrush("TextSecondaryBrush"),
            };
        }

        var customButton = CreateTintButton(
            customContent,
            hasCustom ? "自定义底色（点击修改）" : "自定义底色",
            selected: hasCustom);
        customButton.Click += (_, _) => _ = PickCustomTintAsync();
        TintPanel.Children.Add(customButton);
    }

    private static Grid CreateSplitTintDot(Color darkTint, Color lightTint)
    {
        var dot = new Grid
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(12),
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 24, 24) },
        };
        dot.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, darkTint.R, darkTint.G, darkTint.B)),
            VerticalAlignment = VerticalAlignment.Top,
            Height = 12,
        });
        dot.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, lightTint.R, lightTint.G, lightTint.B)),
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 12,
        });
        dot.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
        });
        return dot;
    }

    private static Button CreateTintButton(UIElement content, string tooltip, bool selected)
    {
        var button = new Button
        {
            Width = 36,
            Height = 36,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = ThemeBrush(selected ? "SegmentSelectedBrush" : "TransparentBrush"),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(18),
            Content = content,
        };
        ToolTipService.SetToolTip(button, tooltip);
        AutomationProperties.SetName(button, tooltip);
        return button;
    }

    private void TintButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index })
        {
            return;
        }

        _settings.Current.WindowTintMode = Math.Clamp(index, 0, Appearance.TintCount - 1);
        _settings.Current.CustomTintColor = string.Empty;
        _settings.Save();
        BuildTintSwatches();
        ApplyPreviewTheme();
    }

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

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Title = "自定义底色",
            Content = picker,
            PrimaryButtonText = "使用这个颜色",
            SecondaryButtonText = "恢复预设",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            var color = picker.Color;
            _settings.Current.CustomTintColor = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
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
        ApplyPreviewTheme();
    }

    private void OpacitySlider_ValueChanged(
        object sender,
        Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        OpacityValue.Text = $"{Math.Round(e.NewValue * 100)}%";
        if (!_appearanceReady)
        {
            return;
        }

        _settings.Current.WindowOpacity = Math.Clamp(1.0 - e.NewValue, 0.1, 1.0);
        ApplyPreviewTheme();
        ScheduleAppearanceSave();
    }

    private void AutoHideToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_appearanceReady)
        {
            return;
        }

        _settings.Current.AutoHide = AutoHideToggle.IsOn;
        _settings.Save();
    }

    private void ScheduleAppearanceSave()
    {
        if (_appearanceSaveTimer is null)
        {
            _appearanceSaveTimer = DispatcherQueue.CreateTimer();
            _appearanceSaveTimer.Interval = TimeSpan.FromMilliseconds(120);
            _appearanceSaveTimer.IsRepeating = false;
            _appearanceSaveTimer.Tick += (_, _) => _settings.Save();
        }

        _appearanceSaveTimer.Stop();
        _appearanceSaveTimer.Start();
    }

    private void ApplyCaptionColors(bool dark)
    {
        try
        {
            var bar = _appWindow.TitleBar;
            var foreground = dark
                ? Color.FromArgb(255, 245, 245, 245)
                : Color.FromArgb(255, 27, 27, 31);
            var inactive = dark
                ? Color.FromArgb(150, 245, 245, 245)
                : Color.FromArgb(150, 27, 27, 31);
            var hover = dark
                ? Color.FromArgb(24, 255, 255, 255)
                : Color.FromArgb(15, 0, 0, 0);
            var pressed = dark
                ? Color.FromArgb(32, 255, 255, 255)
                : Color.FromArgb(26, 0, 0, 0);

            bar.ButtonForegroundColor = foreground;
            bar.ButtonInactiveForegroundColor = inactive;
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonHoverBackgroundColor = hover;
            bar.ButtonHoverForegroundColor = foreground;
            bar.ButtonPressedBackgroundColor = pressed;
            bar.ButtonPressedForegroundColor = foreground;
        }
        catch
        {
            // 旧系统没有可自定义的标题栏按钮颜色，沿用系统默认值
        }
    }

    private void BuildAccentSwatches()
    {
        AccentPanel.Children.Clear();
        _accentRings.Clear();

        var systemAccent = new Windows.UI.ViewManagement.UISettings()
            .GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        AddAccentButton("跟随系统", string.Empty, systemAccent, "跟随系统主题色");

        foreach (var (name, hex) in AccentPresets)
        {
            if (!App.TryParseHexColor(hex, out var color))
            {
                continue;
            }

            AddAccentButton(name, hex, color, name);
        }

        if (_accentHex.Length > 0 &&
            !AccentPresets.Any(item => string.Equals(item.Hex, _accentHex, StringComparison.OrdinalIgnoreCase)) &&
            App.TryParseHexColor(_accentHex, out var custom))
        {
            AddAccentButton("当前自定义", _accentHex, custom, "当前自定义主题色");
        }
    }

    private void AddAccentButton(string name, string hex, Color color, string tooltip)
    {
        var ring = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        var dot = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(color),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var content = new Grid();
        content.Children.Add(ring);
        content.Children.Add(dot);

        var button = new Button
        {
            Width = 38,
            Height = 38,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = content,
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, tooltip);
        button.Click += (_, _) => SelectAccent(hex);
        AccentPanel.Children.Add(button);
        _accentRings[hex] = ring;
    }

    private void SelectAccent(string hex)
    {
        _accentHex = hex ?? string.Empty;
        SaveAppearance();
        ApplyPreviewTheme();
    }

    private void UpdateAccentSelection()
    {
        foreach (var (hex, ring) in _accentRings)
        {
            var selected = string.Equals(hex, _accentHex, StringComparison.OrdinalIgnoreCase);
            ring.BorderBrush = selected
                ? ThemeBrush("TextPrimaryBrush")
                : new SolidColorBrush(Colors.Transparent);
        }
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var mode))
        {
            return;
        }

        _themeMode = Math.Clamp(mode, 0, 2);
        SaveAppearance();
        ApplyPreviewTheme();
    }

    private void UpdateThemeCards()
    {
        StyleThemeCard(ThemeSystemButton, _themeMode == 0);
        StyleThemeCard(ThemeDarkButton, _themeMode == 1);
        StyleThemeCard(ThemeLightButton, _themeMode == 2);
    }

    private static void StyleThemeCard(Button button, bool selected)
    {
        button.BorderThickness = new Thickness(selected ? 2 : 1);
        button.BorderBrush = ThemeBrush(selected ? "AccentBrush" : "ItemCardStrokeBrush");
        button.Background = ThemeBrush(selected ? "NavSelectedBrush" : "ItemCardBrush");
    }

    private void SaveAppearance()
    {
        _settings.Current.ThemeMode = _themeMode;
        _settings.Current.CustomAccentColor = _accentHex;
        _settings.Save();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loginPending || _step <= 0)
        {
            return;
        }

        ShowStep(_step - 1);
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loginPending)
        {
            return;
        }

        switch (_step)
        {
            case 0:
                ShowStep(1);
                break;
            case 1:
                ShowStep(2);
                break;
            default:
                SaveAppearance();
                if (_signedIn)
                {
                    Complete();
                }
                else
                {
                    BeginEmbeddedLogin();
                }

                break;
        }
    }

    private void BeginEmbeddedLogin()
    {
        if (_loginPending)
        {
            return;
        }

        _loginPending = true;
        UpdateNavigation();
        UpdateAccountPanel();
        AccountStatusCard.Visibility = Visibility.Collapsed;
        LoginHintCard.Visibility = Visibility.Collapsed;
        EmbeddedLoginPanel.Visibility = Visibility.Visible;

        if (_loginView is null)
        {
            _loginView = new ICloudLoginView(_service);
            _loginView.LoginSucceeded += OnEmbeddedLoginSucceeded;
            LoginHost.Children.Add(_loginView);
        }

        _loginView.Start();
    }

    private void OnEmbeddedLoginSucceeded(string account)
    {
        _signedIn = true;
        _account = account;
        _loginPending = false;
        EmbeddedLoginPanel.Visibility = Visibility.Collapsed;
        AccountStatusCard.Visibility = Visibility.Visible;
        LoginHintCard.Visibility = Visibility.Visible;
        UpdateAccountPanel();
        UpdateNavigation();
        Complete();
    }

    private void Complete()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        SaveAppearance();
        _settings.Current.OnboardingCompleted = true;
        _settings.Save();
        Finished?.Invoke();
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, 2);
        WelcomePanel.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppearancePanel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        ICloudPanel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStepRail();
        UpdateAccountPanel();
        UpdateNavigation();
    }

    private void UpdateStepRail()
    {
        SetStepVisual(0, Step1Fill, Step1Number, Step1Title, Step1Hint);
        SetStepVisual(1, Step2Fill, Step2Number, Step2Title, Step2Hint);
        SetStepVisual(2, Step3Fill, Step3Number, Step3Title, Step3Hint);
    }

    private void SetStepVisual(
        int index,
        Microsoft.UI.Xaml.Shapes.Ellipse dot,
        TextBlock number,
        TextBlock title,
        TextBlock hint)
    {
        var current = index == _step;
        var done = index < _step;
        var active = current || done;
        dot.Fill = active ? ThemeBrush("AccentBrush") : ThemeBrush("ItemCardBrush");
        dot.Stroke = active
            ? new SolidColorBrush(Colors.Transparent)
            : ThemeBrush("ItemCardStrokeBrush");
        dot.StrokeThickness = active ? 0 : 1;
        number.Foreground = active
            ? new SolidColorBrush(Colors.White)
            : ThemeBrush("TextMutedBrush");
        number.Text = done ? "✓" : (index + 1).ToString();
        title.Foreground = active ? ThemeBrush("TextPrimaryBrush") : ThemeBrush("TextMutedBrush");
        hint.Foreground = current ? ThemeBrush("TextSecondaryBrush") : ThemeBrush("TextMutedBrush");
    }

    private void UpdateNavigation()
    {
        BackButton.Visibility = _step > 0 && !_loginPending
            ? Visibility.Visible
            : Visibility.Collapsed;
        NextButton.IsEnabled = !_loginPending;
        NextButton.Content = _loginPending
            ? "登录中…"
            : _step switch
        {
            0 => "开始设置",
            1 => "下一步",
            _ => _signedIn ? "完成设置" : "登录 iCloud",
        };
    }

    private void UpdateAccountPanel()
    {
        if (_loginPending)
        {
            AccountStatusTitle.Text = "正在 Apple 官方页面登录…";
            AccountStatusHint.Text = "完成双重认证后会自动进入下一步";
            AccountStatusBadgeText.Text = "登录中";
            return;
        }

        if (_signedIn)
        {
            AccountStatusTitle.Text = _account.Length > 0
                ? $"已登录：{_account}"
                : "iCloud 已登录";
            AccountStatusHint.Text = "登录状态有效，可以直接完成初始化";
            AccountStatusBadgeText.Text = "已连接";
            AccountStatusBadge.Background = ThemeBrush("NavSelectedBrush");
            AccountStatusBadgeText.Foreground = ThemeBrush("AccentBrush");
        }
        else
        {
            AccountStatusTitle.Text = "尚未登录 iCloud";
            AccountStatusHint.Text = "点击下一步后会在这里展开 Apple 官方登录页面";
            AccountStatusBadgeText.Text = "待登录";
            AccountStatusBadge.Background = ThemeBrush("LayerFillSecondaryBrush");
            AccountStatusBadgeText.Foreground = ThemeBrush("TextSecondaryBrush");
        }
    }

    private static Brush ThemeBrush(string key) =>
        Application.Current.Resources[key] as Brush
        ?? new SolidColorBrush(Colors.Transparent);
}
