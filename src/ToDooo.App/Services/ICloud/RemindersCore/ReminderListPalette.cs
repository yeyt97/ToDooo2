using System.Text.Json.Nodes;

namespace Reminders.Core;

public sealed record ReminderListColor(string Key, string Name, string Hex);

/// <summary>
/// Apple's reminder list colours, as icloud.com writes them. The CloudKit name is the
/// authoritative part; the RGB and legacy name let every Apple client draw the same colour.
/// </summary>
public static class ReminderListPalette
{
    public static IReadOnlyList<ReminderListColor> All { get; } = new ReminderListColor[]
    {
        new("red", "红色", "#FF3B30"),
        new("orange", "橙色", "#FF9500"),
        new("yellow", "黄色", "#FFCC00"),
        new("green", "绿色", "#34C759"),
        new("lightBlue", "浅蓝色", "#51AAF2"),
        new("blue", "蓝色", "#007AFF"),
        new("indigo", "靛蓝色", "#5856D6"),
        new("pink", "粉色", "#EA426A"),
        new("purple", "紫色", "#C077DB"),
        new("brown", "棕色", "#A2845E"),
        new("gray", "灰色", "#5B6770"),
        new("rose", "玫瑰色", "#D9A69F"),
    };

    public const string DefaultKey = "blue";

    public static ReminderListColor? Find(string? key) =>
        All.FirstOrDefault(color => string.Equals(color.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The JSON string Apple keeps in a List record's Color field.</summary>
    public static string? ColorValue(string key)
    {
        var color = Find(key);
        if (color is null)
        {
            return null;
        }

        var legacyName = color.Key is "red" or "orange" or "yellow" or "green" or "blue" or "purple"
            ? color.Key
            : "custom";
        var value = color.Hex.TrimStart('#');
        var red = Convert.ToInt32(value[..2], 16);
        var green = Convert.ToInt32(value[2..4], 16);
        var blue = Convert.ToInt32(value[4..6], 16);
        return new JsonObject
        {
            ["red"] = Math.Round(red / 255.0, 4),
            ["green"] = Math.Round(green / 255.0, 4),
            ["blue"] = Math.Round(blue / 255.0, 4),
            ["alpha"] = 1,
            ["colorRGBSpace"] = 2,
            ["daHexString"] = color.Hex,
            ["ckSymbolicColorName"] = color.Key,
            ["daSymbolicColorName"] = legacyName,
        }.ToJsonString();
    }
}
