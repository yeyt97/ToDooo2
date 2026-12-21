using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed partial class ICloudClient
{
    private static JsonObject TagFields(string parent, string name) => new()
    {
        ["Name"] = CloudKit.EncryptedString(name),
        ["Type"] = CloudKit.Number(0),
        ["Imported"] = CloudKit.Number(0),
        ["Reminder"] = CloudKit.Reference(parent),
        ["CreationDate"] = CloudKit.Timestamp(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
        ["Deleted"] = CloudKit.Number(0),
    };

    public async Task<JsonObject> AddTag(string id, JsonObject payload, string? baseTag, CancellationToken token)
    {
        var original = (await Cloud.Lookup(id, token)).FirstOrDefault()
            ?? throw CoreException.Bad("No such reminder.");
        var identity = payload.Required("tag_id");
        var ids = CloudKit.Field(original, "HashtagIDs")?.DeepClone() as JsonArray ?? new();
        if (ids.Any(value => value?.ToString() == identity || value?.ToString() == "Hashtag/" + identity))
        {
            return await EditTags(id, new() { ["repair_only"] = true }, baseTag, token);
        }

        if (baseTag is not null && baseTag != original.Text("recordChangeTag"))
        {
            throw new CoreException("CONFLICT", "This reminder changed on another device while you were adding a tag.",
                ToReminder(original)!.ToJsonString());
        }

        ids.Add(identity);
        var fields = UpdateFields(original, new());
        fields["HashtagIDs"] = new JsonObject { ["type"] = "STRING_LIST", ["value"] = ids };
        var tagFields = TagFields(id, payload.Required("name"));
        var result = await Cloud.Modify(new JsonArray(
            CloudKit.Operation("update", id, original.Text("recordChangeTag"), fields),
            CloudKit.Operation("create", "Hashtag/" + identity, null, tagFields, "Hashtag", id)), token);
        var combined = original.DeepClone();
        foreach (var pair in fields)
        {
            combined["fields"]![pair.Key] = pair.Value?.DeepClone();
        }

        await VerifyTags(id, ids.Select(value => ReminderTags.RecordName(value!.ToString())).ToHashSet(),
            [new JsonObject { ["recordName"] = "Hashtag/" + identity, ["fields"] = tagFields.DeepClone() }], token);
        var saved = MergeResult(combined, result);
        saved["related_records"] = new JsonArray(
            result.First(record => record.Text("recordName") == "Hashtag/" + identity)!.DeepClone());
        return saved;
    }

    public async Task<JsonObject> EditTags(string id, JsonObject payload, string? baseTag, CancellationToken token)
    {
        var original = (await Cloud.Lookup(id, token)).FirstOrDefault()
            ?? throw CoreException.Bad("No such reminder.");
        var repair = payload.Flag("repair_only");
        var linked = (CloudKit.Field(original, "HashtagIDs") as JsonArray ?? new())
            .Select(value => ReminderTags.RecordName(value!.ToString()))
            .ToHashSet();
        var desired = payload.Array("tags");
        var names = linked
            .Concat(desired.Select(tag => tag!.Required("id")))
            .Concat(payload.Array("previous_ids").Select(value => value!.ToString()))
            .Distinct()
            .ToArray();
        var records = (names.Length == 0
                ? new JsonArray()
                : await Cloud.LookupMany(names, token, true))
            .OfType<JsonObject>()
            .ToDictionary(record => record.Required("recordName"));

        JsonObject ConflictSnapshot()
        {
            var snapshot = Snapshot(original);
            snapshot["tag_records"] = new JsonArray(records.Values
                .Where(record => linked.Contains(record.Required("recordName")) && CloudKit.Int(record, "Deleted") == 0)
                .Select(record => (JsonNode)new JsonObject
                {
                    ["id"] = record.Required("recordName"),
                    ["name"] = CloudKit.Text(record, "Name"),
                })
                .ToArray());
            return snapshot;
        }

        var operations = new JsonArray();
        var touched = new List<JsonObject>();
        void Change(JsonObject record, JsonObject fields)
        {
            if (ReminderTags.IsLegacy(record))
            {
                fields["Name"] ??= CloudKit.EncryptedString(CloudKit.Text(record, "Name") ?? "");
                fields["Type"] = CloudKit.Number(0);
                fields["Imported"] = CloudKit.Number(0);
            }

            var changed = (JsonObject)record.DeepClone();
            foreach (var pair in fields)
            {
                changed["fields"]![pair.Key] = pair.Value?.DeepClone();
            }

            touched.Add(changed);
            operations.Add(CloudKit.Operation("update", record.Required("recordName"),
                record.Text("recordChangeTag"), fields, "Hashtag"));
        }

        if (repair)
        {
            foreach (var record in records.Values.Where(record =>
                         linked.Contains(record.Required("recordName"))
                         && ReminderTags.IsLegacy(record)
                         && CloudKit.Field(record, "Reminder").Text("recordName") == id
                         && CloudKit.Int(record, "Deleted") == 0))
            {
                Change(record, new()
                {
                    ["Name"] = CloudKit.EncryptedString(CloudKit.Text(record, "Name") ?? ""),
                    ["Type"] = CloudKit.Number(0),
                    ["Imported"] = CloudKit.Number(0),
                });
            }
        }
        else
        {
            foreach (var tag in desired)
            {
                var value = tag ?? throw CoreException.Bad("A tag change is missing its identity.");
                var tagId = value.Required("id");
                var name = value.Required("name");
                if (records.TryGetValue(tagId, out var record))
                {
                    if (CloudKit.Field(record, "Reminder").Text("recordName") != id)
                    {
                        throw CoreException.Bad("This tag belongs to another reminder. Refresh before editing tags.");
                    }

                    var nameField = record["fields"]?["Name"];
                    if (CloudKit.Int(record, "Deleted") != 0
                        || CloudKit.Text(record, "Name") != name
                        || nameField.Text("type") != "STRING"
                        || nameField.Flag("isEncrypted") != true
                        || ReminderTags.IsLegacy(record))
                    {
                        var fields = new JsonObject
                        {
                            ["Name"] = CloudKit.EncryptedString(name),
                            ["Deleted"] = CloudKit.Number(0),
                        };
                        if (ReminderTags.IsLegacy(record))
                        {
                            fields["Type"] = CloudKit.Number(0);
                            fields["Imported"] = CloudKit.Number(0);
                        }

                        Change(record, fields);
                    }
                }
                else
                {
                    var fields = TagFields(id, name);
                    operations.Add(CloudKit.Operation("create", tagId, null, fields, "Hashtag", id));
                    touched.Add(new JsonObject
                    {
                        ["recordName"] = tagId,
                        ["recordType"] = "Hashtag",
                        ["fields"] = fields.DeepClone(),
                    });
                }
            }

            var wanted = desired.Select(tag => tag!.Required("id")).ToHashSet();
            foreach (var record in records.Values.Where(record =>
                         (linked.Contains(record.Required("recordName"))
                          || payload.Array("previous_ids").Any(value => value!.ToString() == record.Required("recordName")))
                         && !wanted.Contains(record.Required("recordName"))
                         && CloudKit.Field(record, "Reminder").Text("recordName") == id
                         && CloudKit.Int(record, "Deleted") == 0))
            {
                Change(record, new() { ["Deleted"] = CloudKit.Number(1) });
            }
        }

        var desiredIds = repair ? linked : desired.Select(tag => tag!.Required("id")).ToHashSet();
        // Recover an atomic write whose reply was lost, including removing the
        // final tag, without inventing an unsupported resolution token.
        if (operations.Count == 0 && linked.SetEquals(desiredIds))
        {
            var recovered = Snapshot(original);
            recovered["related_records"] = new JsonArray(records.Values.Select(record => (JsonNode)record.DeepClone()).ToArray());
            return recovered;
        }

        if (!repair && baseTag is not null && baseTag != original.Text("recordChangeTag"))
        {
            throw new CoreException("CONFLICT", "This reminder changed on another device while you were editing its tags.",
                ConflictSnapshot().ToJsonString());
        }

        var parentFields = UpdateFields(original, new());
        if (!repair)
        {
            parentFields["HashtagIDs"] = new JsonObject
            {
                ["type"] = "STRING_LIST",
                ["value"] = new JsonArray(desiredIds
                    .Select(value => JsonValue.Create(value["Hashtag/".Length..]))
                    .ToArray()),
            };
        }

        operations.Insert(0, CloudKit.Operation("update", id, original.Text("recordChangeTag"), parentFields));
        JsonArray result;
        try
        {
            result = await Cloud.Modify(operations, token);
        }
        catch (CoreException error) when (error.Code == "CONFLICT")
        {
            throw new CoreException("CONFLICT",
                "This reminder or its tags changed on another device. Review the conflict before retrying.",
                ConflictSnapshot().ToJsonString());
        }

        foreach (var pair in parentFields)
        {
            original["fields"]![pair.Key] = pair.Value?.DeepClone();
        }

        var saved = MergeResult(original, result);
        foreach (var changed in touched)
        {
            var returned = result.First(record => record.Text("recordName") == changed.Text("recordName"))!;
            changed["recordChangeTag"] = returned["recordChangeTag"]?.DeepClone();
            records[changed.Required("recordName")] = changed;
        }

        await VerifyTags(id, desiredIds, touched, token);
        saved["related_records"] = new JsonArray(records.Values.Select(record => (JsonNode)record.DeepClone()).ToArray());
        return saved;
    }

    private async Task VerifyTags(string id, HashSet<string> ids, IEnumerable<JsonObject> expected, CancellationToken token)
    {
        var tags = expected.ToArray();
        var confirmed = (await Cloud.LookupMany(tags.Select(tag => tag.Required("recordName")).Prepend(id), token, true))
            .OfType<JsonObject>()
            .ToDictionary(record => record.Required("recordName"));
        var matches = confirmed.TryGetValue(id, out var parent)
            && ids.SetEquals((CloudKit.Field(parent, "HashtagIDs") as JsonArray ?? new())
                .Select(value => ReminderTags.RecordName(value!.ToString())));
        foreach (var tag in tags)
        {
            if (!confirmed.TryGetValue(tag.Required("recordName"), out var actual))
            {
                matches = false;
                continue;
            }

            foreach (var field in new[] { "Name", "Type", "Imported", "Deleted" })
            {
                if (!tag["fields"]!.AsObject().ContainsKey(field))
                {
                    continue;
                }

                if (tag["fields"]![field].Text("type") != actual["fields"]?[field].Text("type")
                    || !JsonNode.DeepEquals(CloudKit.Field(tag, field), CloudKit.Field(actual, field)))
                {
                    matches = false;
                }

                if (field == "Name"
                    && tag["fields"]![field].Flag("isEncrypted") == true
                    && actual["fields"]?[field].Flag("isEncrypted") != true)
                {
                    matches = false;
                }
            }
        }

        if (!matches)
        {
            throw new CoreException("OPERATION_REJECTED",
                "iCloud did not keep the tag changes. They remain saved on this PC and will be retried.");
        }
    }
}
