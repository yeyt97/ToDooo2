using System.Text.Json.Nodes;

namespace Reminders.Core;

public static class ReminderTags
{
    public const string Hint = "Separate tags with spaces or commas. Remove a name to remove its tag.";

    public static string[] Parse(string text) =>
        Normalize(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(part => part.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries)));

    public static string[] Normalize(IEnumerable<string> names)
    {
        var result = new List<string>();
        foreach (var raw in names)
        {
            var name = raw.Trim().TrimStart('#').Trim();
            if (name.Length is 0 or > 128 || name.Any(character =>
                    char.IsControl(character) || character is ',' or '，' or '#'))
            {
                throw CoreException.Bad("Each tag must be 1-128 characters and cannot contain commas or # inside the name.");
            }

            if (!result.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(name);
            }
        }

        return result.ToArray();
    }

    internal static string[] Names(JsonNode? tags)
    {
        if (tags is not JsonArray values || values.Any(value =>
                value is not JsonValue text || !text.TryGetValue<string>(out _)))
        {
            throw CoreException.Bad("Tags must be a list of names.");
        }

        return Normalize(values.Select(value => value!.GetValue<string>()));
    }

    internal static string RecordName(string id) =>
        id.StartsWith("Hashtag/", StringComparison.Ordinal) ? id : "Hashtag/" + id;

    internal static bool IsLegacy(JsonNode record)
    {
        var name = record["fields"]?["Name"];
        return name.Text("type") == "ENCRYPTED_BYTES"
            && name.Flag("isEncrypted") != true
            && record["fields"] is JsonObject fields
            && !fields.ContainsKey("Type")
            && !fields.ContainsKey("Imported")
            && fields.All(pair => pair.Key is "Name" or "Reminder" or "CreationDate" or "Deleted")
            && CloudKit.Field(record, "Reminder").Text("recordName") is not null;
    }
}
