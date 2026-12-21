using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ToDooo.Models;

namespace ToDooo.Services;

/// <summary>一次 iCloud 日历服务请求的响应。</summary>
public sealed record AppleCalendarResponse(
    int StatusCode,
    string Body,
    string? Location = null,
    string? ETag = null);

public delegate Task<AppleCalendarResponse> AppleCalendarTransportHandler(
    string method,
    string url,
    string? body,
    string? contentType,
    string? accept,
    IReadOnlyDictionary<string, string> headers,
    CancellationToken token);

/// <summary>同步引擎对远端日历的全部需求；CalDAV 与 iCloud 日历服务各有一个实现。</summary>
public interface ICalendarClient : IDisposable
{
    Task<string> ConnectAsync(CancellationToken token = default);

    Task<List<CalendarSource>> GetCalendarsAsync(CancellationToken token = default);

    Task<List<RawCalendarItem>> QueryEventsAsync(
        string calendarHref, DateTime from, DateTime to, CancellationToken token = default);

    Task<string> CreateEventAsync(
        string calendarHref, string resourceName, string ics, CancellationToken token = default);

    Task<(string Ics, string ETag)> GetEventAsync(
        string resourceHref, DateTime around, CancellationToken token = default);

    Task UpdateEventAsync(
        string resourceHref, string ics, string? etag, CancellationToken token = default);

    Task DeleteEventAsync(
        string resourceHref, string? etag = null, DateTime? around = null,
        CancellationToken token = default);
}

/// <summary>
/// iCloud 日历网页服务（calendarws）客户端，复用提醒事项的 iCloud 登录会话。
/// 只登录一次后即可用同一份 Cookie 访问 /ca/startup、/ca/events、/ca/events/{日历}/{事件}。
/// 协议细节参考 Skykeep（quince-icloud/src/calendar.rs）。
/// </summary>
public sealed class AppleCalendarClient : ICalendarClient
{
    private const string ClientVersion = "5.1";
    private const string RequestId = "4";
    private const int MaxWindowDays = 28;

    private readonly AppleCalendarTransportHandler _transport;
    private readonly Func<CancellationToken, Task<string>> _serviceUrl;
    private readonly Dictionary<string, string?> _ctags = new(StringComparer.Ordinal);
    private string? _root;
    private DateTime _cachedFrom;
    private DateTime _cachedTo;
    private Dictionary<string, List<RawCalendarItem>>? _cachedItems;

    public AppleCalendarClient(
        AppleCalendarTransportHandler transport,
        Func<CancellationToken, Task<string>> serviceUrl)
    {
        _transport = transport;
        _serviceUrl = serviceUrl;
    }

    public async Task<string> ConnectAsync(CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(_root))
        {
            var root = await _serviceUrl(token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new CalDavException("当前 iCloud 账号没有可用的日历服务。", 404);
            }

            _root = root.TrimEnd('/');
        }

        return _root;
    }

    public async Task<List<CalendarSource>> GetCalendarsAsync(CancellationToken token = default)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var response = await SendAsync(
            "GET", "/ca/startup",
            new (string Key, string Value)[]
            {
                ("startDate", today),
                ("endDate", today),
                ("usertz", LocalZoneId()),
            },
            null, token).ConfigureAwait(false);
        EnsureSuccess(response, "读取日历列表");

        var sources = new List<CalendarSource>();
        if (Parse(response.Body) is not { } json ||
            json["Collection"] is not JsonArray collections)
        {
            return sources;
        }

        var order = 0;
        foreach (var node in collections.OfType<JsonObject>())
        {
            var kind = Text(node, "supportedType");
            if (!string.IsNullOrEmpty(kind) &&
                !string.Equals(kind, "Event", StringComparison.OrdinalIgnoreCase))
            {
                // Apple 的 Collection 里也会混入提醒事项列表等，只保留事件日历。
                continue;
            }

            var guid = Text(node, "guid");
            if (string.IsNullOrEmpty(guid))
            {
                continue;
            }

            _ctags[guid] = Text(node, "ctag");
            sources.Add(new CalendarSource
            {
                Href = guid,
                DisplayName = Text(node, "title") is { Length: > 0 } title ? title : "未命名",
                Color = NormalizeColor(Text(node, "color")),
                SortOrder = (int)(Long(node["order"]) ?? order),
            });
            order++;
        }

        return sources;
    }

    public async Task<List<RawCalendarItem>> QueryEventsAsync(
        string calendarHref, DateTime from, DateTime to, CancellationToken token = default)
    {
        await ConnectAsync(token).ConfigureAwait(false);

        var fromDate = from.Date;
        var toDate = to.Date;
        if (_cachedItems is null || _cachedFrom != fromDate || _cachedTo != toDate)
        {
            _cachedItems = await LoadWindowAsync(fromDate, toDate, token).ConfigureAwait(false);
            _cachedFrom = fromDate;
            _cachedTo = toDate;
        }

        return _cachedItems.TryGetValue(calendarHref.Trim('/'), out var items)
            ? items
            : new List<RawCalendarItem>();
    }

    public async Task<string> CreateEventAsync(
        string calendarHref, string resourceName, string ics, CancellationToken token = default)
    {
        await ConnectAsync(token).ConfigureAwait(false);

        var calendarGuid = calendarHref.Trim('/');
        var parsed = ParseIcs(ics) ?? throw new CalDavException("日程内容无法解析。", 400);
        var guid = Guid.NewGuid().ToString().ToUpperInvariant();

        var eventObject = new JsonObject();
        var zoneId = LocalZoneId();
        ApplyManagedFields(eventObject, guid, calendarGuid, null, parsed, zoneId);
        var body = new JsonObject
        {
            ["Event"] = eventObject,
            ["ClientState"] = BuildClientState(calendarGuid),
        };
        if (!string.IsNullOrWhiteSpace(parsed.RRule))
        {
            var recurrence = BuildRecurrence(guid, parsed.RRule);
            body["Recurrence"] = new JsonArray(recurrence);
            eventObject["recurrence"] = recurrence["guid"]!.GetValue<string>();
        }

        var day = Day(parsed.Start);
        var response = await SendAsync(
            "POST", $"/ca/events/{Uri.EscapeDataString(calendarGuid)}/{Uri.EscapeDataString(guid)}",
            new (string Key, string Value)[]
            {
                ("usertz", QueryZoneId(zoneId)),
                ("startDate", day),
                ("endDate", day),
            },
            body.ToJsonString(), token).ConfigureAwait(false);
        EnsureSuccess(response, "新建日程");

        return calendarGuid + "/" + guid + ".ics";
    }

    public async Task<(string Ics, string ETag)> GetEventAsync(
        string resourceHref, DateTime around, CancellationToken token = default)
    {
        await ConnectAsync(token).ConfigureAwait(false);
        var (calendarGuid, eventGuid) = ParseResourceHref(resourceHref);
        var detail = await GetDetailAsync(calendarGuid, eventGuid, Day(around), LocalZoneId(), token)
            .ConfigureAwait(false);
        var existing = detail is null ? null : EventOf(detail);
        if (existing is null)
        {
            return (string.Empty, string.Empty);
        }

        return (EventToIcs(existing), Text(existing, "etag") ?? string.Empty);
    }

    public async Task UpdateEventAsync(
        string resourceHref, string ics, string? etag, CancellationToken token = default)
    {
        await ConnectAsync(token).ConfigureAwait(false);

        var (calendarGuid, eventGuid) = ParseResourceHref(resourceHref);
        var parsed = ParseIcs(ics) ?? throw new CalDavException("日程内容无法解析。", 400);
        var initialDay = Day(parsed.Start);
        var initialZone = LocalZoneId();
        var detail = await GetDetailAsync(calendarGuid, eventGuid, initialDay, initialZone, token)
            .ConfigureAwait(false);
        var existing = detail is null ? null : EventOf(detail);
        if (existing is null)
        {
            throw new CalDavException("这条日程在 iCloud 上已经不存在，请刷新后再试。", 404);
        }

        var occurrence = IsOccurrence(eventGuid);
        var zoneId = string.IsNullOrWhiteSpace(Text(existing, "tz"))
            ? LocalZoneId()
            : Text(existing, "tz")!;
        var day = Day(EventWallTime(parsed, zoneId));
        var eventObject = (JsonObject)existing.DeepClone();
        ApplyManagedFields(eventObject, eventGuid, calendarGuid,
            etag ?? Text(existing, "etag"), parsed, zoneId);
        if (occurrence)
        {
            // 循环日程里单独改一次：标记成系列的一次例外，只作用于这一次。
            eventObject["changeRecurring"] = "this";
            eventObject["recurrenceException"] = true;
            eventObject["hadRecurrence"] = true;
        }

        var body = new JsonObject
        {
            ["Event"] = eventObject,
            ["ClientState"] = BuildClientState(calendarGuid),
        };
        if (detail!["Alarm"] is JsonArray alarms && alarms.Count > 0)
        {
            body["Alarm"] = alarms.DeepClone();
        }
        if (detail["Recurrence"] is JsonArray recurrences && recurrences.Count > 0)
        {
            body["Recurrence"] = recurrences.DeepClone();
        }

        if (!occurrence)
        {
            if (!string.IsNullOrWhiteSpace(parsed.RRule))
            {
                var recurrence = BuildRecurrence(eventGuid, parsed.RRule);
                body["Recurrence"] = new JsonArray(recurrence);
                eventObject["recurrence"] = recurrence["guid"]!.GetValue<string>();
            }
            else if (eventObject["recurrence"] is not null)
            {
                eventObject["recurrence"] = null;
            }
        }

        var path = $"/ca/events/{Uri.EscapeDataString(calendarGuid)}/{Uri.EscapeDataString(eventGuid)}";
        if (occurrence)
        {
            path += "/this";
        }

        var response = await SendAsync(
            "POST", path,
            new (string Key, string Value)[]
            {
                ("usertz", QueryZoneId(zoneId)),
                ("startDate", day),
                ("endDate", day),
            },
            body.ToJsonString(), token).ConfigureAwait(false);
        EnsureSuccess(response, "更新日程");
    }

    public async Task DeleteEventAsync(
        string resourceHref, string? etag = null, DateTime? around = null,
        CancellationToken token = default)
    {
        await ConnectAsync(token).ConfigureAwait(false);

        var (calendarGuid, eventGuid) = ParseResourceHref(resourceHref);
        var occurrence = IsOccurrence(eventGuid);
        var day = Day(around ?? DayFromOccurrence(eventGuid) ?? DateTime.Today);
        var body = new JsonObject
        {
            ["Event"] = new JsonObject
            {
                ["guid"] = eventGuid,
                ["pGuid"] = calendarGuid,
                ["etag"] = etag ?? string.Empty,
            },
            ["ClientState"] = BuildClientState(calendarGuid),
        };
        var path = $"/ca/events/{Uri.EscapeDataString(calendarGuid)}/{Uri.EscapeDataString(eventGuid)}";
        if (occurrence)
        {
            path += "/this";
        }

        var response = await SendAsync(
            "POST", path,
            new (string Key, string Value)[]
            {
                ("usertz", LocalZoneId()),
                ("startDate", day),
                ("endDate", day),
                ("methodOverride", "DELETE"),
            },
            body.ToJsonString(), token).ConfigureAwait(false);
        if (response.StatusCode == 404)
        {
            var detail = await GetDetailAsync(
                calendarGuid, eventGuid, day, LocalZoneId(), token).ConfigureAwait(false);
            if (detail is null || EventOf(detail) is null)
            {
                return;
            }

            throw new CalDavException("删除日程失败：iCloud 上仍然存在这条日程。", 404);
        }

        EnsureSuccess(response, "删除日程");
    }

    public void Dispose()
    {
    }

    // ---------- 读取 ----------

    private async Task<Dictionary<string, List<RawCalendarItem>>> LoadWindowAsync(
        DateTime fromDate, DateTime toDate, CancellationToken token)
    {
        var chunks = new List<(DateTime Start, DateTime End)>();
        for (var start = fromDate; start <= toDate; start = start.AddDays(MaxWindowDays))
        {
            var end = start.AddDays(MaxWindowDays - 1);
            if (end > toDate)
            {
                end = toDate;
            }

            chunks.Add((start, end));
        }

        if (chunks.Count == 0)
        {
            chunks.Add((fromDate, fromDate));
        }

        var zone = LocalZoneId();
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = chunks.Select(async chunk =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await FetchEventsAsync(chunk.Start, chunk.End, zone, token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();
        var pages = await Task.WhenAll(tasks).ConfigureAwait(false);

        var result = new Dictionary<string, List<RawCalendarItem>>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            foreach (var item in page)
            {
                if (!result.TryGetValue(item.CalendarHref, out var list))
                {
                    result[item.CalendarHref] = list = new List<RawCalendarItem>();
                }

                if (!list.Exists(existing =>
                        string.Equals(existing.ResourceHref, item.ResourceHref, StringComparison.Ordinal)))
                {
                    list.Add(item);
                }
            }
        }

        return result;
    }

    private async Task<List<RawCalendarItem>> FetchEventsAsync(
        DateTime start, DateTime end, string zone, CancellationToken token)
    {
        var response = await SendAsync(
            "GET", "/ca/events",
            new (string Key, string Value)[]
            {
                ("usertz", zone),
                ("startDate", Day(start)),
                ("endDate", Day(end)),
            },
            null, token).ConfigureAwait(false);
        EnsureSuccess(response, "读取日程");

        var items = new List<RawCalendarItem>();
        if (Parse(response.Body) is not { } json || json["Event"] is not JsonArray events)
        {
            return items;
        }

        foreach (var node in events.OfType<JsonObject>())
        {
            var calendarGuid = Text(node, "pGuid");
            var guid = Text(node, "guid");
            if (string.IsNullOrEmpty(calendarGuid) || string.IsNullOrEmpty(guid))
            {
                continue;
            }

            var ics = EventToIcs(node);
            if (string.IsNullOrEmpty(ics))
            {
                continue;
            }

            items.Add(new RawCalendarItem
            {
                CalendarHref = calendarGuid,
                ResourceHref = calendarGuid + "/" + guid + ".ics",
                ETag = Text(node, "etag") ?? string.Empty,
                Ics = ics,
            });
        }

        return items;
    }

    private async Task<JsonObject?> GetDetailAsync(
        string calendarGuid, string eventGuid, string day, string zone, CancellationToken token)
    {
        var response = await SendAsync(
            "GET",
            $"/ca/eventdetail/{Uri.EscapeDataString(calendarGuid)}/{Uri.EscapeDataString(eventGuid)}",
            new (string Key, string Value)[]
            {
                ("usertz", zone),
                ("startDate", day),
                ("endDate", day),
            },
            null, token).ConfigureAwait(false);
        if (response.StatusCode == 404)
        {
            return null;
        }

        if (response.StatusCode is < 200 or >= 300)
        {
            EnsureSuccess(response, "读取日程详情");
        }

        return Parse(response.Body) ??
               throw new CalDavException("iCloud 返回的日程详情无法解析。", 502);
    }

    private async Task<AppleCalendarResponse> SendAsync(
        string method, string path, (string Key, string Value)[] extra,
        string? body, CancellationToken token)
    {
        var root = await ConnectAsync(token).ConfigureAwait(false);
        var query = new List<(string Key, string Value)>
        {
            ("clientVersion", ClientVersion),
            ("requestID", RequestId),
            ("lang", "en-us"),
        };
        query.AddRange(extra);
        var url = root + path + "?" + string.Join("&", query.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

        return await _transport(
            method, url, body,
            body is null ? null : "application/json",
            "application/json, text/javascript",
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            token).ConfigureAwait(false);
    }

    private static void EnsureSuccess(AppleCalendarResponse response, string what)
    {
        if (response.StatusCode is >= 200 and < 300)
        {
            return;
        }

        if (response.StatusCode is 401 or 403 or 421)
        {
            throw new CalDavAuthException("iCloud 登录已失效，请重新登录。", 401);
        }

        if (response.StatusCode == 409)
        {
            throw new CalDavException("这条日程在别处被改过，请先刷新再改。", 409);
        }

        if (response.StatusCode == 404)
        {
            throw new CalDavException($"{what}：iCloud 上已经找不到这条日程。", 404);
        }

        var status = response.StatusCode is 429 or >= 500 ? 0 : response.StatusCode;
        throw new CalDavException($"{what}失败（HTTP {response.StatusCode}）。", status);
    }

    // ---------- Apple 事件 ↔ ICS ----------

    private static string EventToIcs(JsonObject evt)
    {
        var guid = Text(evt, "guid");
        if (string.IsNullOrEmpty(guid))
        {
            return string.Empty;
        }

        var allDay = evt["allDay"] is JsonValue dayFlag &&
                     dayFlag.TryGetValue<bool>(out var isAllDay) && isAllDay;
        var zoneName = Text(evt, "tz");
        var start = ParseAppleDate(evt["startDate"], allDay, zoneName);
        if (start is null)
        {
            return string.Empty;
        }

        var end = ParseAppleDate(evt["endDate"], allDay, zoneName);
        if (end is null)
        {
            var minutes = Long(evt["duration"]) ?? 30;
            end = allDay ? start.Value.Date.AddDays(1) : start.Value.AddMinutes(Math.Max(minutes, 1));
        }

        if (end < start)
        {
            end = start;
        }

        var ics = new StringBuilder();
        ics.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//ToDooo//iCloud//EN\r\nBEGIN:VEVENT\r\n");
        ics.Append("UID:").Append(guid).Append("\r\n");
        if (allDay)
        {
            ics.Append("DTSTART;VALUE=DATE:").Append(start.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
            ics.Append("DTEND;VALUE=DATE:").Append(end.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        else
        {
            ics.Append("DTSTART:").Append(start.Value.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)).Append("\r\n");
            ics.Append("DTEND:").Append(end.Value.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)).Append("\r\n");
        }

        AppendText(ics, "SUMMARY", Text(evt, "title") ?? string.Empty);
        AppendText(ics, "LOCATION", Text(evt, "location") ?? string.Empty);
        AppendText(ics, "DESCRIPTION", Text(evt, "description") ?? string.Empty);
        AppendText(ics, "URL", Text(evt, "url") ?? string.Empty);
        if (evt["transparent"] is JsonValue freeFlag &&
            freeFlag.TryGetValue<bool>(out var isFree) && isFree)
        {
            ics.Append("TRANSP:TRANSPARENT\r\n");
        }

        ics.Append("END:VEVENT\r\nEND:VCALENDAR\r\n");
        return ics.ToString();
    }

    private static void AppendText(StringBuilder ics, string name, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        ics.Append(name).Append(':').Append(IcsCalendar.EscapeText(value)).Append("\r\n");
    }

    private static DateTime? ParseAppleDate(JsonNode? node, bool allDay, string? zoneName)
    {
        if (node is not JsonArray array || array.Count < 6)
        {
            return null;
        }

        var year = (int)(Long(array[1]) ?? 0);
        var month = (int)(Long(array[2]) ?? 0);
        var day = (int)(Long(array[3]) ?? 0);
        var hour = (int)(Long(array[4]) ?? 0);
        var minute = (int)(Long(array[5]) ?? 0);
        if (year < 1 || year > 9999 || month is < 1 or > 12 || day is < 1 or > 31 ||
            hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return null;
        }

        DateTime value;
        try
        {
            value = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        if (allDay)
        {
            return value;
        }

        if (!string.IsNullOrWhiteSpace(zoneName) &&
            !string.Equals(zoneName, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
                return TimeZoneInfo.ConvertTimeToUtc(value, zone).ToLocalTime();
            }
            catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // 不认识的时区名按本地墙上时间处理。
            }
        }

        if (string.Equals(zoneName, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime();
        }

        return DateTime.SpecifyKind(value, DateTimeKind.Local);
    }

    private static JsonArray AppleDate(DateTime value)
    {
        var y = value.Year;
        var m = value.Month;
        var d = value.Day;
        var h = value.Hour;
        var min = value.Minute;
        return new JsonArray(y * 10000 + m * 100 + d, y, m, d, h, min, h * 60 + min);
    }

    private static readonly string[] WeekCodes = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

    private static JsonObject BuildRecurrence(string eventGuid, string rrule)
    {
        string? freq = null;
        var interval = 1;
        long? count = null;
        string? until = null;
        var weekDays = new List<string>();
        var monthDays = new List<long>();
        var months = new List<long>();
        string? position = null;

        foreach (var part in rrule.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = part[..equals].Trim().ToUpperInvariant();
            var value = part[(equals + 1)..].Trim();
            switch (key)
            {
                case "FREQ":
                    freq = value.ToLowerInvariant();
                    break;
                case "INTERVAL":
                    if (int.TryParse(value, out var number) && number > 0)
                    {
                        interval = number;
                    }

                    break;
                case "COUNT":
                    if (long.TryParse(value, out var total) && total > 0)
                    {
                        count = total;
                    }

                    break;
                case "UNTIL":
                    until = value;
                    break;
                case "BYDAY":
                    foreach (var raw in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var item = raw.Trim().ToUpperInvariant();
                        var code = item.Length >= 2 ? item[^2..] : item;
                        if (!WeekCodes.Contains(code))
                        {
                            continue;
                        }

                        if (!weekDays.Contains(code))
                        {
                            weekDays.Add(code);
                        }

                        var prefix = item[..^2];
                        if (prefix.Length > 0)
                        {
                            position = prefix switch
                            {
                                "1" => "1st",
                                "2" => "2nd",
                                "3" => "3rd",
                                "4" => "4th",
                                "-1" => "last",
                                _ => position,
                            };
                        }
                    }

                    break;
                case "BYMONTHDAY":
                    foreach (var raw in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (long.TryParse(raw, out var day) && day is >= 1 and <= 31)
                        {
                            monthDays.Add(day);
                        }
                    }

                    break;
                case "BYMONTH":
                    foreach (var raw in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (long.TryParse(raw, out var month) && month is >= 1 and <= 12)
                        {
                            months.Add(month);
                        }
                    }

                    break;
            }
        }

        var rid = eventGuid + "*MME-RID";
        var recurrence = new JsonObject
        {
            ["guid"] = rid,
            ["pGuid"] = eventGuid,
            ["freq"] = freq ?? "daily",
            ["interval"] = interval,
        };
        if (count is > 0)
        {
            recurrence["count"] = count;
        }
        else if (!string.IsNullOrWhiteSpace(until))
        {
            var digits = until.Length >= 8 && until[..8].All(char.IsDigit) ? until[..8] : null;
            if (digits is not null &&
                DateTime.TryParseExact(digits, "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var untilDate))
            {
                recurrence["until"] = AppleDate(untilDate.Date.AddHours(23).AddMinutes(59));
            }
        }

        if (weekDays.Count > 0 && (freq is "weekly" or "monthly" or "yearly"))
        {
            recurrence["weekDays"] = new JsonArray(weekDays.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());
        }

        if (position is not null)
        {
            recurrence["frequencyDays"] = position;
        }

        if (freq == "monthly" && monthDays.Count > 0)
        {
            recurrence["byDay"] = new JsonArray(monthDays.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());
        }

        if (freq == "yearly" && months.Count > 0)
        {
            recurrence["byMonth"] = new JsonArray(months.Select(m => (JsonNode)JsonValue.Create(m)!).ToArray());
        }

        return recurrence;
    }

    private sealed record ParsedEvent(
        string Uid, string Summary, string Location, string Description, string Url,
        DateTime Start, DateTime End, bool AllDay, bool? Transparent, string RRule);

    private static ParsedEvent? ParseIcs(string ics)
    {
        var parsed = IcsCalendar.ParseEvents(ics).FirstOrDefault();
        if (parsed is null)
        {
            return null;
        }

        var end = parsed.End ?? (parsed.IsAllDay
            ? parsed.Start.Date.AddDays(1)
            : parsed.Start.AddMinutes(Math.Max(parsed.Duration.TotalMinutes, 1)));
        bool? transparent = parsed.Transp.ToUpperInvariant() switch
        {
            "TRANSPARENT" => true,
            "OPAQUE" => false,
            _ => null,
        };
        return new ParsedEvent(
            parsed.Uid, parsed.Summary, parsed.Location, parsed.Description, parsed.Url,
            parsed.Start, end, parsed.IsAllDay, transparent, parsed.RRule);
    }

    private static void ApplyManagedFields(
        JsonObject body, string guid, string calendarGuid, string? etag, ParsedEvent parsed,
        string zoneId)
    {
        var allDay = parsed.AllDay;
        var start = allDay ? parsed.Start.Date : WallTime(parsed.Start, zoneId);
        var end = allDay ? parsed.End.Date : WallTime(parsed.End, zoneId);
        var minutes = (long)Math.Max(0, (parsed.End.ToUniversalTime() - parsed.Start.ToUniversalTime()).TotalMinutes);

        body["guid"] = guid;
        body["pGuid"] = calendarGuid;
        body["etag"] = etag is null ? null : JsonValue.Create(etag);
        body["title"] = parsed.Summary;
        body["location"] = parsed.Location;
        body["description"] = parsed.Description;
        body["url"] = string.IsNullOrEmpty(parsed.Url) ? null : JsonValue.Create(parsed.Url);
        body["startDate"] = AppleDate(start);
        body["endDate"] = AppleDate(end);
        body["localStartDate"] = AppleDate(start);
        body["localEndDate"] = AppleDate(end);
        body["duration"] = minutes;
        body["allDay"] = allDay;
        body["tz"] = allDay ? null : JsonValue.Create(zoneId);
        body["icon"] = 0;
        body["extendedDetailsAreIncluded"] = true;
        if (parsed.Transparent is { } transparent)
        {
            body["transparent"] = transparent;
        }

        if (!body.ContainsKey("recurrence"))
        {
            body["recurrence"] = null;
        }

        if (!body.ContainsKey("changeRecurring"))
        {
            body["changeRecurring"] = null;
        }

        if (!body.ContainsKey("alarms"))
        {
            body["alarms"] = new JsonArray();
        }

        if (!body.ContainsKey("invitees"))
        {
            body["invitees"] = new JsonArray();
        }

        if (!body.ContainsKey("hasAttachments"))
        {
            body["hasAttachments"] = false;
        }

        if (!body.ContainsKey("isJunk"))
        {
            body["isJunk"] = false;
        }

        if (!body.ContainsKey("readOnly"))
        {
            body["readOnly"] = false;
        }
    }

    private JsonObject BuildClientState(string calendarGuid)
    {
        var entry = new JsonObject { ["guid"] = calendarGuid };
        if (_ctags.TryGetValue(calendarGuid, out var ctag) && !string.IsNullOrEmpty(ctag))
        {
            entry["ctag"] = ctag;
        }

        return new JsonObject
        {
            ["Collection"] = new JsonArray(entry),
            ["fullState"] = false,
            ["userTime"] = 0,
            ["alarmRange"] = 60,
        };
    }

    private static JsonObject? EventOf(JsonObject detail) => detail["Event"] switch
    {
        JsonObject obj => obj,
        JsonArray array => array.OfType<JsonObject>().FirstOrDefault(),
        _ => null,
    };

    private static bool IsOccurrence(string eventGuid) =>
        eventGuid.Contains("__", StringComparison.Ordinal);

    private static DateTime? DayFromOccurrence(string eventGuid)
    {
        var index = eventGuid.IndexOf("__", StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }

        var suffix = eventGuid[(index + 2)..];
        if (suffix.Length < 15)
        {
            return null;
        }

        var stamp = suffix[..15];
        if (DateTime.TryParseExact(stamp, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().Date;
        }

        return null;
    }

    private static (string CalendarGuid, string EventGuid) ParseResourceHref(string resourceHref)
    {
        var trimmed = resourceHref.Trim().Trim('/');
        var slash = trimmed.LastIndexOf('/');
        var calendarGuid = slash > 0 ? trimmed[..slash] : string.Empty;
        var leaf = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        if (leaf.EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
        {
            leaf = leaf[..^4];
        }

        return (calendarGuid, leaf);
    }

    private static string LocalZoneId()
    {
        try
        {
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) &&
                !string.IsNullOrWhiteSpace(iana))
            {
                return iana;
            }
        }
        catch (TimeZoneNotFoundException)
        {
        }

        return "UTC";
    }

    private static DateTime EventWallTime(ParsedEvent parsed, string zoneId) =>
        parsed.AllDay ? parsed.Start.Date : WallTime(parsed.Start, zoneId);

    private static DateTime WallTime(DateTime localValue, string zoneId)
    {
        var wall = DateTime.SpecifyKind(localValue, localValue.Kind == DateTimeKind.Unspecified
            ? DateTimeKind.Local
            : localValue.Kind).ToUniversalTime();
        if (string.IsNullOrWhiteSpace(zoneId) ||
            string.Equals(zoneId, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            return DateTime.SpecifyKind(wall, DateTimeKind.Utc);
        }

        try
        {
            return TimeZoneInfo.ConvertTimeFromUtc(wall, TimeZoneInfo.FindSystemTimeZoneById(zoneId));
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return DateTime.SpecifyKind(wall, DateTimeKind.Utc);
        }
    }

    private static string QueryZoneId(string zoneId)
    {
        if (string.IsNullOrWhiteSpace(zoneId))
        {
            return "UTC";
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zoneId, out var iana) &&
            !string.IsNullOrWhiteSpace(iana))
        {
            return iana;
        }

        return zoneId;
    }

    private static string Day(DateTime value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string NormalizeColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return string.Empty;
        }

        var hex = color.Trim();
        if (!hex.StartsWith('#'))
        {
            hex = "#" + hex;
        }

        return hex.Length == 7 ? hex + "FF" : hex;
    }

    private static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node, string key)
    {
        if (node is not JsonObject obj)
        {
            return null;
        }

        return obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    private static long? Long(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<int>(out var small))
        {
            return small;
        }

        if (value.TryGetValue<double>(out var real))
        {
            return (long)real;
        }

        if (value.TryGetValue<string>(out var text) &&
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
