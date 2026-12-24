using System.Text.Json.Nodes;
using Reminders.Core;
using ToDooo.Cli;
using ToDooo.Services.Cli;

namespace ToDooo.Services.ICloud;

/// <summary>
/// 把 iCloud 引擎的提醒列表能力接到 CLI 的纯 DTO 接口上。
/// 颜色在这一层归一化：CLI 可以收调色板键、中文名或十六进制值，
/// 引擎只接受稳定的调色板键。
/// </summary>
internal sealed class ICloudReminderListGateway(ICloudRemindersService service) : IReminderListGateway
{
    private const string DefaultColor = ReminderListPalette.DefaultKey;

    public async Task<ReminderListCollectionDto> GetListsAsync(CancellationToken token = default)
    {
        try
        {
            var rows = await service.CallAsync("lists", null, token) as JsonArray ?? new JsonArray();
            return await BuildAsync(rows, token);
        }
        catch (Exception exception)
        {
            throw Translate(exception);
        }
    }

    public async Task<ReminderListCollectionDto> CreateListAsync(
        string title,
        string? color,
        CancellationToken token = default)
    {
        var cleanTitle = title.Trim();
        if (cleanTitle.Length == 0)
        {
            throw new CliException(CliErrorCodes.InvalidInput, "列表名称不能为空。");
        }

        var colorKey = ResolveColor(color, useDefault: true);
        try
        {
            var rows = await service.CallAsync("create_list", new JsonObject
            {
                ["title"] = cleanTitle,
                ["color"] = colorKey,
            }, token) as JsonArray ?? new JsonArray();
            return await BuildAsync(rows, token);
        }
        catch (Exception exception)
        {
            throw Translate(exception);
        }
    }

    public async Task<ReminderListCollectionDto> UpdateListAsync(
        string id,
        string? title,
        string? color,
        CancellationToken token = default)
    {
        var cleanTitle = title?.Trim();
        if (cleanTitle is { Length: 0 })
        {
            throw new CliException(CliErrorCodes.InvalidInput, "列表名称不能为空。");
        }

        var colorKey = string.IsNullOrWhiteSpace(color) ? null : ResolveColor(color, useDefault: false);
        if (cleanTitle is null && colorKey is null)
        {
            throw new CliException(CliErrorCodes.Usage, "修改列表至少要给新名称或新颜色。");
        }

        JsonArray rows;
        var renamed = false;
        try
        {
            if (cleanTitle is not null)
            {
                rows = await service.CallAsync("rename_list", new JsonObject
                {
                    ["id"] = id,
                    ["title"] = cleanTitle,
                }, token) as JsonArray ?? new JsonArray();
                renamed = true;
            }
            else
            {
                rows = await service.CallAsync("lists", null, token) as JsonArray ?? new JsonArray();
            }

            if (colorKey is not null)
            {
                rows = await service.CallAsync("set_list_color", new JsonObject
                {
                    ["id"] = id,
                    ["color"] = colorKey,
                }, token) as JsonArray ?? new JsonArray();
            }

            return await BuildAsync(rows, token);
        }
        catch (Exception exception)
        {
            var error = Translate(exception);
            if (renamed && colorKey is not null)
            {
                throw new CliException(error.Code, "列表已重命名，但修改颜色失败：" + error.Message);
            }

            throw error;
        }
    }

    public async Task<ReminderListCollectionDto> DeleteListAsync(string id, CancellationToken token = default)
    {
        try
        {
            var rows = await service.CallAsync("delete_list", new JsonObject
            {
                ["id"] = id,
            }, token) as JsonArray ?? new JsonArray();
            return await BuildAsync(rows, token);
        }
        catch (Exception exception)
        {
            throw Translate(exception);
        }
    }

    private async Task<ReminderListCollectionDto> BuildAsync(JsonArray rows, CancellationToken token)
    {
        var settings = await service.CallAsync("settings", null, token) as JsonObject;
        return Build(rows, settings);
    }

    private static ReminderListCollectionDto Build(JsonArray rows, JsonObject? settings)
    {
        var entries = new List<(JsonObject Row, string Id, string Title, string Color, string? Key)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (Flag(row, "is_group"))
            {
                continue;
            }

            var id = Text(row, "id");
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            var colorHex = Text(row, "color_hex");
            var colorKey = Text(row, "color_key");
            var palette = ReminderListPalette.Find(colorKey)
                ?? ReminderListPalette.All.FirstOrDefault(item =>
                    string.Equals(item.Hex, colorHex, StringComparison.OrdinalIgnoreCase));
            entries.Add((row, id, Text(row, "title"), colorHex, palette?.Key));
        }

        var defaultId = Text(settings, "default_list_id");
        if (defaultId.Length == 0 || !entries.Any(entry => string.Equals(entry.Id, defaultId, StringComparison.Ordinal)))
        {
            defaultId = entries.FirstOrDefault().Id ?? string.Empty;
        }

        var result = new ReminderListCollectionDto
        {
            DefaultList = defaultId.Length == 0 ? null : defaultId,
        };

        var position = 0;
        foreach (var entry in entries)
        {
            var palette = ReminderListPalette.Find(entry.Key);
            result.Lists.Add(new ReminderListDto
            {
                Id = entry.Id,
                Title = entry.Title.Length == 0 ? "未命名列表" : entry.Title,
                Color = entry.Color,
                ColorKey = entry.Key,
                ColorName = palette?.Name,
                OpenCount = Number(entry.Row, "open_count"),
                TotalCount = Number(entry.Row, "total_count"),
                Position = position++,
                IsDefault = string.Equals(entry.Id, defaultId, StringComparison.Ordinal),
            });
        }

        return result;
    }

    private static string ResolveColor(string? raw, bool useDefault)
    {
        var value = raw?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            if (useDefault)
            {
                return DefaultColor;
            }

            throw new CliException(CliErrorCodes.InvalidInput, "列表颜色不能为空。");
        }

        var byKey = ReminderListPalette.All.FirstOrDefault(item =>
            string.Equals(item.Key, value, StringComparison.OrdinalIgnoreCase));
        if (byKey is not null)
        {
            return byKey.Key;
        }

        var byName = ReminderListPalette.All.FirstOrDefault(item =>
            string.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase));
        if (byName is not null)
        {
            return byName.Key;
        }

        var hex = value.StartsWith('#') ? value : "#" + value;
        var byHex = ReminderListPalette.All.FirstOrDefault(item =>
            string.Equals(item.Hex, hex, StringComparison.OrdinalIgnoreCase));
        if (byHex is not null)
        {
            return byHex.Key;
        }

        var choices = string.Join("、", ReminderListPalette.All.Select(item => $"{item.Key}（{item.Name}）"));
        throw new CliException(CliErrorCodes.InvalidInput,
            $"不认识的列表颜色：{raw}。可选：{choices}，或者 #RRGGBB。");
    }

    private static CliException Translate(Exception exception) => exception switch
    {
        CliException cli => cli,
        CoreException { Code: "AUTH_REQUIRED" } =>
            new CliException(CliErrorCodes.NeedsAttention,
                "iCloud 未登录或登录已失效，请先在 ToDooo2 里重新登录。"),
        CoreException { Code: "NETWORK" or "TIMEOUT" } core =>
            new CliException(CliErrorCodes.Network, core.Message),
        CoreException { Code: "BAD_REQUEST" } core =>
            new CliException(CliErrorCodes.InvalidInput, core.Message),
        _ => new CliException(CliErrorCodes.Internal, exception.Message),
    };

    private static string Text(JsonObject? row, string key) =>
        row?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : string.Empty;

    private static int Number(JsonObject row, string key)
    {
        if (row[key] is not JsonValue value)
        {
            return 0;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        return value.TryGetValue<long>(out var wide) ? (int)Math.Clamp(wide, 0, int.MaxValue) : 0;
    }

    private static bool Flag(JsonObject row, string key)
    {
        if (row[key] is not JsonValue value)
        {
            return false;
        }

        if (value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        return value.TryGetValue<int>(out var number) && number != 0;
    }
}
