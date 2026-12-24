using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Reminders.Core;
using ToDooo.Services;
using ToDooo.Services.ICloud;
using Windows.Storage.Streams;

namespace ToDooo.Views;

/// <summary>
/// 可嵌入的 iCloud 登录组件：在宿主页面内打开 Apple 官方登录页并接管登录结果，
/// 首次启动向导和设置页共用同一套 WebView2 流程。
/// </summary>
public sealed partial class ICloudLoginView : UserControl
{
    private readonly ICloudRemindersService _service;
    private ICloudRegion _region = ICloudRegion.MainlandChina;
    private readonly List<WebView2> _views = new();
    private readonly Dictionary<WebView2, WebView2> _parents = new();
    private readonly List<Task> _pendingPopups = new();
    private readonly Dictionary<string, string> _authHeaders = new(StringComparer.OrdinalIgnoreCase);
    private CoreWebView2Environment? _environment;
    private CoreWebView2ControllerOptions? _options;
    private Task _importChain = Task.CompletedTask;
    private bool _initialized;
    private bool _closed;
    private bool _finished;
    private bool _importing;

    public string Account { get; private set; } = string.Empty;

    public event Action<string>? LoginSucceeded;

    public ICloudLoginView(ICloudRemindersService service)
    {
        _service = service;
        InitializeComponent();
    }

    /// <summary>开始加载 Apple 登录页；可重复调用，只会初始化一次。</summary>
    public void Start()
    {
        if (_initialized || _closed)
        {
            return;
        }

        _initialized = true;
        _ = InitializeAsync();
    }

    /// <summary>宿主关闭或收起登录面板时停止接收后续回调。</summary>
    public void Stop()
    {
        _closed = true;
    }

    private async Task InitializeAsync()
    {
        try
        {
            var folder = Path.Combine(AppPaths.Root, "WebView2");
            _environment = await CoreWebView2Environment.CreateWithOptionsAsync(
                null, folder, new CoreWebView2EnvironmentOptions());
            _options = _environment.CreateCoreWebView2ControllerOptions();
            _options.ProfileName = _region == ICloudRegion.MainlandChina ? "AppleSignInChina" : "AppleSignIn";
            _options.IsInPrivateModeEnabled = true;
            await Browser.EnsureCoreWebView2Async(_environment, _options);
            if (_closed)
            {
                return;
            }

            Configure(Browser);
            Browser.CoreWebView2.Navigate(_region.RemindersUrl);
            StatusText.Text = "在 Apple 官方页面登录并完成双重认证，成功后会自动继续。";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"无法打开登录页面：{exception.Message}";
        }
    }

    private void Configure(WebView2 view)
    {
        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri != "about:blank"
                && (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !_region.IsAppleUri(uri)))
            {
                e.Cancel = true;
                StatusText.Text = "只允许在 Apple 的登录页面内操作。";
            }
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (!_closed && !_finished && !e.IsSuccess
                && e.WebErrorStatus is not (CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted))
            {
                StatusText.Text = $"登录页加载失败：{e.WebErrorStatus}";
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (_closed || _importing || !AppleSignInPolicy.IsPopupUri(e.Uri, _region))
            {
                return;
            }

            var deferral = e.GetDeferral();
            _pendingPopups.Add(OpenPopupAsync(view, e, deferral));
        };
        core.WindowCloseRequested += (_, _) => ReturnToParent(view);
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebResourceResponseReceived += (_, e) =>
        {
            if (_closed || _finished || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
                || !_region.IsAppleUri(uri))
            {
                return;
            }

            if (AppleSignInPolicy.Stage(uri, _region) == "authentication")
            {
                foreach (var header in new[] { "X-Apple-TwoSV-Trust-Token", "X-Apple-Session-Token" })
                {
                    if (e.Response.Headers.Contains(header))
                    {
                        _authHeaders[header] = e.Response.Headers.GetHeader(header);
                    }
                }
            }

            if (e.Response.StatusCode != 200 || !_region.IsSetupUri(uri)
                || AppleSignInPolicy.AccountEndpoint(uri) is not ("accountLogin" or "validate" or "loginOrCreateAccount"))
            {
                return;
            }

            _importChain = QueueImportAsync(_importChain, view.CoreWebView2, e);
        };
    }

    private async Task OpenPopupAsync(WebView2 parent, CoreWebView2NewWindowRequestedEventArgs e, Windows.Foundation.Deferral deferral)
    {
        WebView2? child = null;
        try
        {
            child = new WebView2();
            _views.Add(child);
            BrowserHost.Children.Add(child);
            await child.EnsureCoreWebView2Async(_environment!, _options!);
            if (_closed)
            {
                return;
            }

            Configure(child);
            e.NewWindow = child.CoreWebView2;
            _parents[child] = parent;
            parent.Visibility = Visibility.Collapsed;
        }
        catch
        {
            if (child is not null)
            {
                BrowserHost.Children.Remove(child);
                _views.Remove(child);
                child.Close();
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ReturnToParent(WebView2 view)
    {
        if (!_parents.Remove(view, out var parent))
        {
            return;
        }

        BrowserHost.Children.Remove(view);
        _views.Remove(view);
        view.Close();
        parent.Visibility = Visibility.Visible;
    }

    private async Task QueueImportAsync(Task previous, CoreWebView2 core, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        await previous;
        if (_closed || _finished)
        {
            return;
        }

        try
        {
            var response = JsonNode.Parse(await ReadSignInStream(await e.Response.GetContentAsync()));
            if (!AppleSignInPolicy.CanImportAccount(response) || response is null)
            {
                return;
            }

            var request = e.Request.Content is { } content ? JsonNode.Parse(await ReadSignInStream(content)) : null;
            var account = response["dsInfo"]?["appleId"]?.GetValue<string>()
                ?? response["dsInfo"]?["primaryEmail"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(account))
            {
                return;
            }

            var clientId = new Uri(e.Request.Uri).Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2))
                .FirstOrDefault(p => p[0] == "clientId") is { Length: 2 } pair
                ? Uri.UnescapeDataString(pair[1])
                : null;
            await ConnectAsync(core, account, request, clientId);
        }
        catch (OperationCanceledException) when (_closed)
        {
        }
        catch (Exception exception)
        {
            StatusText.Text = $"登录会话导入失败：{exception.Message}";
        }
    }

    private async Task ConnectAsync(CoreWebView2 core, string account, JsonNode? request, string? clientId)
    {
        if (_closed || _finished || _importing)
        {
            return;
        }

        try
        {
            _importing = true;
            StatusText.Text = "正在验证并保存 iCloud 会话…";
            var cookies = await core.CookieManager.GetCookiesAsync("");
            var state = new JsonObject
            {
                ["session_token"] = request?["dsWebAuthToken"]?.DeepClone()
                    ?? (_authHeaders.TryGetValue("X-Apple-Session-Token", out var session) ? JsonValue.Create(session) : null),
                ["trust_token"] = _authHeaders.TryGetValue("X-Apple-TwoSV-Trust-Token", out var trust)
                    ? JsonValue.Create(trust)
                    : request?["trustToken"]?.DeepClone(),
                ["account_country"] = request?["accountCountryCode"]?.DeepClone(),
                ["browser_cookie_session"] = true,
                ["user_agent"] = core.Settings.UserAgent,
                ["client_id"] = clientId ?? Guid.NewGuid().ToString(),
                ["cookies"] = SerializeCookies(cookies),
            };
            await _service.CallAsync("browser_login", new JsonObject
            {
                ["apple_id"] = account,
                ["state"] = state,
                ["icloud_region"] = _region.Id,
            });
            _finished = true;
            Account = account;
            StatusText.Text = "登录成功";
            LoginSucceeded?.Invoke(account);
        }
        catch (Exception exception)
        {
            StatusText.Text = $"登录未完成：{exception.Message}";
        }
        finally
        {
            _importing = false;
        }
    }

    private JsonArray SerializeCookies(IEnumerable<CoreWebView2Cookie> cookies) => new(cookies
        .Where(c => _region.IsAppleHost(c.Domain.TrimStart('.')))
        .Select(c => new JsonObject
        {
            ["name"] = c.Name,
            ["value"] = c.Value,
            ["domain"] = c.Domain,
            ["path"] = c.Path,
            ["http_only"] = c.IsHttpOnly,
            ["expires"] = c.IsSession ? 0 : (long)c.Expires,
        })
        .Cast<JsonNode>()
        .ToArray());

    private static async Task<string> ReadSignInStream(IRandomAccessStream? stream)
    {
        if (stream is null)
        {
            throw new InvalidDataException();
        }

        using var input = stream.GetInputStreamAt(0).AsStreamForRead();
        using var reader = new StreamReader(input);
        var buffer = new char[2 * 1024 * 1024 + 1];
        var length = await reader.ReadBlockAsync(buffer.AsMemory());
        if (length == buffer.Length)
        {
            throw new InvalidDataException();
        }

        return new string(buffer, 0, length);
    }

    private void RegionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RegionBox.SelectedItem is ComboBoxItem { Tag: string id } && ICloudRegion.Find(id) is { } region)
        {
            _region = region;
            if (_initialized && Browser.CoreWebView2 is { } core)
            {
                _authHeaders.Clear();
                core.Navigate(_region.RemindersUrl);
                StatusText.Text = "已切换账户区域，请重新登录。";
            }
        }
    }
}
