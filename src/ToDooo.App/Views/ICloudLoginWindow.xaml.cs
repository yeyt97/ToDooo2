using System.IO;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ToDooo.Interop;
using ToDooo.Services;
using ToDooo.Services.ICloud;
using Windows.Graphics;

namespace ToDooo.Views;

/// <summary>
/// 独立登录门禁窗口，内部直接嵌入 <see cref="ICloudLoginView"/>。
/// 仅用于已完成初始化但会话失效的启动场景；首次启动的登录嵌在向导第三步。
/// </summary>
public sealed partial class ICloudLoginWindow : Window
{
    private readonly SettingsService _settings;
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly ICloudLoginView _loginView;
    private bool _notified;
    private bool _loaded;

    public event Action<bool>? LoginFinished;

    public ICloudLoginWindow(ICloudRemindersService service, SettingsService? settings = null)
    {
        _settings = settings ?? new SettingsService();
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));
        ConfigureWindow();
        ApplyTheme();

        _loginView = new ICloudLoginView(service);
        LoginHost.Children.Add(_loginView);
        _loginView.LoginSucceeded += _ =>
        {
            if (_notified)
            {
                return;
            }

            _notified = true;
            LoginFinished?.Invoke(true);
        };

        Closed += (_, _) =>
        {
            _loginView.Stop();
            if (!_notified)
            {
                _notified = true;
                LoginFinished?.Invoke(false);
            }
        };
    }

    private void ConfigureWindow()
    {
        _appWindow.Title = "登录 iCloud";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        SystemBackdrop = new DesktopAcrylicBackdrop();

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

        try
        {
            var scale = Math.Max(1.0, NativeMethods.GetDpiForWindow(_hwnd) / 96.0);
            var work = DisplayArea.GetFromWindowId(
                _appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var width = Math.Min((int)Math.Round(1020 * scale), Math.Max(480, work.Width - 48));
            var height = Math.Min((int)Math.Round(790 * scale), Math.Max(400, work.Height - 48));
            _appWindow.MoveAndResize(new RectInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2,
                width,
                height));
        }
        catch
        {
            // 摆位失败不影响登录
        }
    }

    private void ApplyTheme()
    {
        var mode = (ThemeMode)Math.Clamp(_settings.Current.ThemeMode, 0, 2);
        Root.RequestedTheme = Appearance.ToElementTheme(mode);
        var dark = Appearance.IsDark(mode);
        ThemePalette.Apply(
            dark,
            _settings.Current.WindowOpacity,
            (Appearance.TintMode)Math.Clamp(
                _settings.Current.WindowTintMode, 0, Appearance.TintCount - 1),
            _settings.Current.CustomTintColor);
        App.ApplyAccentColor(_settings.Current.CustomAccentColor);

        var darkFlag = dark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(
            _hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));
        try
        {
            var bar = _appWindow.TitleBar;
            var foreground = dark
                ? Windows.UI.Color.FromArgb(255, 245, 245, 245)
                : Windows.UI.Color.FromArgb(255, 27, 27, 31);
            bar.ButtonForegroundColor = foreground;
            bar.ButtonInactiveForegroundColor = dark
                ? Windows.UI.Color.FromArgb(150, 245, 245, 245)
                : Windows.UI.Color.FromArgb(150, 27, 27, 31);
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonHoverBackgroundColor = dark
                ? Windows.UI.Color.FromArgb(24, 255, 255, 255)
                : Windows.UI.Color.FromArgb(15, 0, 0, 0);
            bar.ButtonHoverForegroundColor = foreground;
            bar.ButtonPressedBackgroundColor = dark
                ? Windows.UI.Color.FromArgb(32, 255, 255, 255)
                : Windows.UI.Color.FromArgb(26, 0, 0, 0);
            bar.ButtonPressedForegroundColor = foreground;
        }
        catch
        {
            // 旧系统沿用默认按钮颜色
        }
    }

    private void Root_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        _loginView.Start();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _loginView.Stop();
        if (!_notified)
        {
            _notified = true;
            LoginFinished?.Invoke(false);
        }

        Close();
    }
}
