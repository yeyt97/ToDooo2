using Reminders.Core;

namespace ToDooo.Services.ICloud;

/// <summary>让日历复用提醒事项已经登录并持久化的 iCloud 会话。</summary>
internal sealed class ICloudCalendarTransport(ICloudRemindersService service)
{
    public async Task<string> GetServiceUrlAsync(CancellationToken token)
    {
        var url = await service.GetCalendarServiceUrlAsync(token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new CalDavException("当前 iCloud 账号没有可用的日历服务。", 404);
        }

        return url;
    }

    public async Task<AppleCalendarResponse> SendAsync(
        string method,
        string url,
        string? body,
        string? contentType,
        string? accept,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken token)
    {
        try
        {
            var response = await service.SendCalendarRequestAsync(
                method, url, body, contentType, accept, headers, token).ConfigureAwait(false);
            return new AppleCalendarResponse(
                response.Status, response.Body, response.Location, response.ETag);
        }
        catch (CoreException exception) when (exception.Code is "AUTH_REQUIRED" or "2FA_REQUIRED")
        {
            throw new CalDavAuthException("iCloud 登录已失效，请重新登录。", 401, exception);
        }
        catch (CoreException exception) when (exception.Code == "NETWORK")
        {
            throw new CalDavException("连接 iCloud 失败，请检查网络。", 0, exception);
        }
        catch (CoreException exception)
        {
            throw new CalDavException(exception.Message, 502, exception);
        }
    }
}
