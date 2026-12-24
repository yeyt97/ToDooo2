using System.Text.Json;
using System.Text.Json.Nodes;
using CoreReminderService = Reminders.Core.ReminderService;

namespace ToDooo.Services.ICloud;

/// <summary>
/// 提醒事项 iCloud 引擎的宿主包装。真正的协议实现在 RemindersCore/（改造自
/// Psavvas/Reminders-for-Windows 的 MIT 许可 Reminders.Core），这里只做 JSON 便利调用。
/// </summary>
public sealed class ICloudRemindersService : IAsyncDisposable
{
    private readonly CoreReminderService _engine;
    public string AppleId => _engine.Account;
    public bool IsLocalDemo => _engine.IsLocalDemo;

    public ICloudRemindersService(string dataDirectory, bool useLocalDemo = false)
    {
        _engine = useLocalDemo
            ? CoreReminderService.OpenDemo(dataDirectory)
            : new CoreReminderService(dataDirectory);
    }

    public Task StartAsync(CancellationToken token = default) => _engine.StartAsync(token);

    /// <summary>引擎的同步/认证事件（sync_finished、sync_error 等），界面据此刷新。</summary>
    public event Action<string, JsonElement>? EventReceived
    {
        add => _engine.EventReceived += value;
        remove => _engine.EventReceived -= value;
    }

    public event Action<string>? Diagnostic
    {
        add => _engine.Diagnostic += value;
        remove => _engine.Diagnostic -= value;
    }

    public async Task<JsonNode?> CallAsync(string method, JsonObject? parameters = null, CancellationToken token = default)
    {
        var payload = JsonSerializer.SerializeToElement(parameters ?? new JsonObject());
        var result = await _engine.CallAsync(method, payload, token).ConfigureAwait(false);
        return JsonNode.Parse(result.GetRawText());
    }

    /// <summary>当前登录态；restoring 为真时表示正在用已保存的会话恢复，先等它落定。</summary>
    public async Task<ICloudAuthState> GetAuthStateAsync(CancellationToken token = default)
    {
        var status = await CallAsync("auth_status", null, token).ConfigureAwait(false) as JsonObject;
        return new ICloudAuthState(
            Authenticated: status?["authenticated"]?.GetValue<bool>() == true,
            Restoring: status?["restoring"]?.GetValue<bool>() == true,
            SignedOut: status?["signed_out"]?.GetValue<bool>() == true,
            AppleId: status?["apple_id"]?.GetValue<string>() ?? string.Empty);
    }

    /// <summary>启动后等待已保存会话恢复完成；没有保存过账户时立即返回未登录。</summary>
    public async Task<ICloudAuthState> WaitForRestoreAsync(TimeSpan timeout, CancellationToken token = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var state = await GetAuthStateAsync(token).ConfigureAwait(false);
            if (!state.Restoring) return state;
            if (DateTime.UtcNow >= deadline) return state;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
    }

    public async Task SignOutAsync(bool purge = false, CancellationToken token = default)
    {
        await CallAsync("sign_out", new JsonObject { ["purge"] = purge }, token).ConfigureAwait(false);
    }

    public async Task<string?> GetCalendarServiceUrlAsync(CancellationToken token = default)
    {
        var result = await CallAsync("calendar_service_url", null, token).ConfigureAwait(false) as JsonObject;
        return result?["url"]?.GetValue<string>();
    }

    public async Task<ICloudCalendarResponse> SendCalendarRequestAsync(
        string method, string url, string? body, string? contentType, string? accept,
        IReadOnlyDictionary<string, string>? headers, CancellationToken token)
    {
        var headerValues = new JsonObject();
        if (headers is not null)
        {
            foreach (var (key, value) in headers)
            {
                headerValues[key] = value;
            }
        }

        var result = await CallAsync("calendar_request", new JsonObject
        {
            ["method"] = method,
            ["url"] = url,
            ["body"] = body,
            ["content_type"] = contentType,
            ["accept"] = accept,
            ["headers"] = headerValues,
        }, token).ConfigureAwait(false) as JsonObject;
        return new ICloudCalendarResponse(
            result?["status"]?.GetValue<int>() ?? 0,
            result?["body"]?.GetValue<string>() ?? string.Empty,
            result?["location"]?.GetValue<string>(),
            result?["etag"]?.GetValue<string>());
    }

    public ValueTask DisposeAsync() => _engine.DisposeAsync();
}

public sealed record ICloudAuthState(bool Authenticated, bool Restoring, bool SignedOut, string AppleId);

public sealed record ICloudCalendarResponse(int Status, string Body, string? Location, string? ETag);
