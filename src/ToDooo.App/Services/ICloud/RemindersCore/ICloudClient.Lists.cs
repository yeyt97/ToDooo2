using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed partial class ICloudClient
{
    private const int DeleteBatchSize = 200;

    public async Task<JsonObject> CreateList(string title, string colorKey, CancellationToken token)
    {
        var colorValue = ReminderListPalette.ColorValue(colorKey)
            ?? throw CoreException.Bad("Unknown reminder list colour.").WithPresentation("ErrorInvalidReminderListColour");
        var id = "List/" + Guid.NewGuid().ToString().ToUpperInvariant();
        var fields = new JsonObject
        {
            // Apple stores a list's Name as an encrypted string; without isEncrypted
            // CloudKit treats it as raw bytes and refuses the record.
            ["Name"] = CloudKit.EncryptedString(title),
            ["Deleted"] = CloudKit.Number(0),
            ["IsGroup"] = CloudKit.Number(0),
            ["Color"] = CloudKit.String(colorValue),
            ["IsLinkedToAccount"] = CloudKit.Number(1),
            ["SortingStyle"] = CloudKit.String("manual"),
            ["ResolutionTokenMap"] = CloudKit.ResolutionTokens(
                new[] { "name", "deleted", "isGroup", "color", "isLinkedToAccount", "sortingStyle" }),
        };
        var result = await Cloud.Modify(CloudKit.Operation("create", id, null, fields, "List"), token);
        return MergeListRecord(new JsonObject
        {
            ["recordName"] = id,
            ["recordType"] = "List",
            ["fields"] = fields.DeepClone(),
        }, result);
    }

    public async Task<JsonObject> RenameList(string listId, string title, CancellationToken token)
    {
        var original = await FreshList(listId, token);
        var fields = new JsonObject
        {
            ["Name"] = CloudKit.EncryptedString(title),
            ["ResolutionTokenMap"] = CloudKit.ResolutionTokens(new[] { "name" }, original),
        };
        var result = await Cloud.Modify(
            CloudKit.Operation("update", listId, original.Text("recordChangeTag"), fields, "List"), token);
        return MergeListRecord(original, result);
    }

    public async Task<JsonObject> SetListColor(string listId, string colorKey, CancellationToken token)
    {
        var colorValue = ReminderListPalette.ColorValue(colorKey)
            ?? throw CoreException.Bad("Unknown reminder list colour.").WithPresentation("ErrorInvalidReminderListColour");
        var original = await FreshList(listId, token);
        var fields = new JsonObject
        {
            ["Color"] = CloudKit.String(colorValue),
            ["ResolutionTokenMap"] = CloudKit.ResolutionTokens(new[] { "color" }, original),
        };
        var result = await Cloud.Modify(
            CloudKit.Operation("update", listId, original.Text("recordChangeTag"), fields, "List"), token);
        return MergeListRecord(original, result);
    }

    /// <summary>
    /// Apple's clients soft-delete a list and every reminder still in it. Deleting only
    /// the list leaves live reminders behind that no list shows, but Calendar can still
    /// display and alert them, so the reminders go first and the list last.
    /// </summary>
    public async Task<JsonArray> DeleteList(string listId, CancellationToken token)
    {
        var list = await FreshList(listId, token);
        var saved = new JsonArray();
        if (CloudKit.Int(list, "Deleted") != 0)
        {
            saved.Add(list.DeepClone());
            return saved;
        }

        var filters = new JsonArray();
        foreach (var (name, value) in new[]
        {
            ("List", CloudKit.Reference(listId)),
            ("includeCompleted", CloudKit.Number(1)),
            ("LookupValidatingReference", CloudKit.Number(1)),
        })
        {
            filters.Add(new JsonObject { ["fieldName"] = name, ["comparator"] = "EQUALS", ["fieldValue"] = value });
        }

        var records = await Cloud.Query("reminderList", filters, token);
        var reminders = records.OfType<JsonObject>()
            .Where(record => record.Text("recordType") == "Reminder"
                && record.Text("recordName") is { Length: > 0 }
                && CloudKit.Int(record, "Deleted") == 0)
            .GroupBy(record => record.Text("recordName")!)
            .Select(group => group.First())
            .ToList();

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var originals = reminders.ToDictionary(record => record.Text("recordName")!, record => record);
        var batch = new JsonArray();
        foreach (var reminder in reminders)
        {
            batch.Add(DeleteOperation(reminder, "Reminder", reminder.Text("recordName")!, reminder.Text("recordChangeTag"), now));
            if (batch.Count < DeleteBatchSize)
            {
                continue;
            }

            await AppendDeletedAsync(batch, originals, saved, token);
            batch = new JsonArray();
        }

        if (batch.Count > 0)
        {
            await AppendDeletedAsync(batch, originals, saved, token);
        }

        var listFields = new JsonObject
        {
            ["Deleted"] = CloudKit.Number(1),
            ["LastModifiedDate"] = CloudKit.Timestamp(now),
            ["ResolutionTokenMap"] = CloudKit.ResolutionTokens(new[] { "deleted", "lastModifiedDate" }, list),
        };
        var result = await Cloud.Modify(
            CloudKit.Operation("update", listId, list.Text("recordChangeTag"), listFields, "List"), token);
        saved.Add(MergeListRecord(list, result));
        return saved;
    }

    private static JsonNode DeleteOperation(JsonNode record, string type, string id, string? tag, long now)
    {
        var fields = new JsonObject
        {
            ["Deleted"] = CloudKit.Number(1),
            ["LastModifiedDate"] = CloudKit.Timestamp(now),
            ["ResolutionTokenMap"] = CloudKit.ResolutionTokens(new[] { "deleted", "lastModifiedDate" }, record),
        };
        return CloudKit.Operation("update", id, tag, fields, type);
    }

    private async Task AppendDeletedAsync(
        JsonArray operations,
        IReadOnlyDictionary<string, JsonObject> originals,
        JsonArray saved,
        CancellationToken token)
    {
        var rows = await Cloud.Modify(operations, token);
        foreach (var operation in operations.OfType<JsonObject>())
        {
            var id = operation["record"]?.Text("recordName");
            if (id is not null && originals.TryGetValue(id, out var original))
            {
                saved.Add(MergeListRecord(original, rows));
            }
        }
    }

    private async Task<JsonObject> FreshList(string listId, CancellationToken token)
    {
        var original = (await Cloud.Lookup(listId, token)).OfType<JsonObject>().FirstOrDefault()
            ?? throw CoreException.Bad($"No such list: {listId}").WithPresentation("ErrorNoSuchReminder", listId);
        if (original.Text("recordType") is { } type && type != "List")
            throw CoreException.Bad("The selected record is not a reminder list.").WithPresentation("ErrorInvalidICloudList");
        return original;
    }

    private static JsonObject MergeListRecord(JsonNode original, JsonArray result)
    {
        var copy = original.DeepClone().AsObject();
        var returned = result.OfType<JsonObject>().FirstOrDefault(r => r.Text("recordName") == original.Text("recordName"))
            ?? throw new CoreException("NETWORK", "iCloud did not return the changed reminder list.")
                .WithPresentation("ErrorUpdatedReminderMissing");
        copy["fields"] ??= new JsonObject();
        if (returned["fields"] is JsonObject changed)
        {
            foreach (var pair in changed)
            {
                copy["fields"]![pair.Key] = pair.Value?.DeepClone();
            }
        }

        if (returned["recordChangeTag"] is { } tag)
        {
            copy["recordChangeTag"] = tag.DeepClone();
        }

        return copy;
    }
}
