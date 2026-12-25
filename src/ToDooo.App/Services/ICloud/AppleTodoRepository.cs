using System.Globalization;
using System.Text.Json.Nodes;
using ToDooo.Models;

namespace ToDooo.Services.ICloud;

// Keeps the original ToDooo view and gestures; only persistence is swapped.
internal sealed class AppleTodoRepository(ICloudRemindersService service) : TodoRepository(AppPaths.DatabasePath)
{
    private readonly Dictionary<long, string> _remoteIds = new();
    private readonly Dictionary<string, long> _localIds = new(StringComparer.Ordinal);
    private readonly Dictionary<long, JsonObject> _snapshots = new();
    private long _next;
    public string? SelectedList { get; set; }
    public JsonArray Lists => Call("lists") as JsonArray ?? new();
    public ICloudRemindersService Service => service;
    public override bool SupportsLocalRecurrence => false;
    public override bool CascadesCompletionToSubtasks => false;

    private string _lastRead = string.Empty;

    private JsonArray ReadRecords()
    {
        var query = new JsonObject { ["include_completed"] = true, ["limit"] = 10000 };
        if (SelectedList is not null) query["list_id"] = SelectedList;
        return Call("reminders", query) as JsonArray ?? new();
    }

    public bool HasChanges() => ReadRecords().ToJsonString() + Lists.ToJsonString() != _lastRead;

    public override IReadOnlyList<string> GetAppleTags()
    {
        var rows = Call("reminders", new JsonObject
        {
            ["include_completed"] = true,
            ["limit"] = 10000,
        }) as JsonArray ?? new();
        return rows.OfType<JsonObject>()
            .SelectMany(ReadTags)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public override List<TodoItem> GetAll()
    {
        var raw = ReadRecords();
        var lists = Lists;
        _lastRead = raw.ToJsonString() + lists.ToJsonString();
        var records = raw.OfType<JsonObject>().ToDictionary(x => Text(x, "id"));
        var listsById = lists.OfType<JsonObject>().ToDictionary(x => Text(x, "id"), x => x);
        var roots = new Dictionary<string, TodoItem>();
        var aliases = (Call("id_aliases") as JsonObject ?? new());
        foreach (var alias in aliases)
            if (_localIds.TryGetValue(alias.Key, out var key) && alias.Value?.GetValue<string>() is { } target) _localIds[target] = key;
        foreach (var (id, row) in records)
        {
            var key = Remember(id, row);
            _ = key;
        }

        var listRanks = new Dictionary<string, int>(StringComparer.Ordinal);
        var manualPositions = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var listIndex = 0;
        foreach (var list in lists.OfType<JsonObject>())
        {
            var listKey = Text(list, "id");
            listRanks[listKey] = listIndex++;
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            if (list["reminder_ids"] is JsonArray orderedIds)
            {
                foreach (var orderedId in orderedIds)
                {
                    var value = orderedId?.ToString();
                    if (!string.IsNullOrEmpty(value)) positions.TryAdd(Bare(value), positions.Count);
                }
            }
            manualPositions[listKey] = positions;
        }
        var recordIndexes = records.Keys.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);

        int CompareRecords(KeyValuePair<string, JsonObject> left, KeyValuePair<string, JsonObject> right)
        {
            var leftKey = OrderKey(left.Key, left.Value);
            var rightKey = OrderKey(right.Key, right.Value);
            var compared = leftKey.CompareTo(rightKey);
            return compared != 0 ? compared : recordIndexes[left.Key].CompareTo(recordIndexes[right.Key]);
        }

        (int ListRank, int Known, int Position) OrderKey(string id, JsonObject row)
        {
            var listId = Text(row, "list_id");
            var listRank = listRanks.GetValueOrDefault(listId, int.MaxValue);
            return manualPositions.TryGetValue(listId, out var positions) && positions.TryGetValue(Bare(id), out var position)
                ? (listRank, 0, position)
                : (listRank, 1, recordIndexes[id]);
        }

        foreach (var entry in records.Where(entry => !records.ContainsKey(Text(entry.Value, "parent_id"))).OrderBy(entry => entry, Comparer<KeyValuePair<string, JsonObject>>.Create(CompareRecords)))
        {
            var (id, row) = entry;
            var key = _localIds[id];
            var listId = Text(row, "list_id");
            var list = listsById.GetValueOrDefault(listId);
            var todo = new TodoItem { Id = key, Title = Text(row, "title"), Note = Text(row, "description"),
                IsDone = Flag(row, "completed"), IsImportant = Flag(row, "flagged"), DueAt = Date(row, "due_date"),
                CompletedAt = Date(row, "completed_date"), CreatedAt = Date(row, "created") ?? DateTime.Now,
                Recurrence = Repeat(row), SortOrder = roots.Count,
                CloudListId = listId, CloudListTitle = Text(list, "title"),
                CloudListColor = SelectedList is null ? Text(list, "color_hex") : null,
                CloudListRank = listRanks.GetValueOrDefault(listId, int.MaxValue) };
            todo.SetAppleTags(ReadTags(row));
            roots[id] = todo;
        }
        foreach (var (id, row) in records.Where(entry => records.ContainsKey(Text(entry.Value, "parent_id"))).OrderBy(entry => entry, Comparer<KeyValuePair<string, JsonObject>>.Create(CompareRecords)))
        {
            var ancestor = Text(row, "parent_id");
            for (var depth = 0; depth < records.Count && records.TryGetValue(ancestor, out var parent); depth++)
            {
                if (roots.TryGetValue(ancestor, out var owner))
                {
                    var subtask = new SubtaskItem { Id = _localIds[id], Title = Text(row, "title"), Note = Text(row, "description"),
                        IsDone = Flag(row, "completed"), DueAt = Date(row, "due_date"), SortOrder = owner.Subtasks.Count };
                    subtask.SetAppleTags(ReadTags(row));
                    owner.Subtasks.Add(subtask);
                    break;
                }
                ancestor = Text(parent, "parent_id");
            }
        }
        return roots.Values.ToList();
    }

    public override void Add(TodoItem item)
    {
        var lists = Lists.OfType<JsonObject>().Where(x => !Flag(x, "is_group")).ToList();
        var defaultList = Call("settings") as JsonObject;
        var requestedList = item.CloudListId;
        var list = lists.Any(x => Text(x, "id") == requestedList) && requestedList.Length > 0
            ? requestedList
            : SelectedList ?? lists.Select(x => Text(x, "id")).FirstOrDefault(x => x == Text(defaultList, "default_list_id"))
                ?? Text(lists.FirstOrDefault(), "id");
        if (list.Length == 0) throw new InvalidOperationException("没有可用的 iCloud 提醒列表。");
        var payload = Fields(item.Title, item.Note, item.DueAt, item.IsDone, item.IsImportant, item.Recurrence, null);
        payload.Remove("completed");
        payload["list_id"] = list;
        payload["tags"] = TagArray(item.AppleTags);
        item.Id = Create(payload);
        var listObject = lists.FirstOrDefault(x => Text(x, "id") == list);
        item.CloudListId = list;
        item.CloudListTitle = Text(listObject, "title");
        item.CloudListColor = SelectedList is null ? Text(listObject, "color_hex") : null;
        item.CloudListRank = listObject is null ? int.MaxValue : lists.IndexOf(listObject);
        item.SortOrder = double.MaxValue;
        RefreshBaseline();
    }

    public override void Update(TodoItem item)
    {
        Update(item.Id, item.Title, item.Note, item.DueAt, item.IsDone, item.IsImportant, item.Recurrence, item.AppleTags);
        RefreshBaseline();
    }
    public override void Delete(long id)
    {
        Remove(id);
        RefreshBaseline();
    }
    public override void AddSubtask(long todoId, SubtaskItem subtask)
    {
        var parent = _snapshots[todoId];
        var payload = Fields(subtask.Title, subtask.Note, subtask.DueAt, subtask.IsDone, null, null, null);
        payload.Remove("completed");
        payload["list_id"] = Text(parent, "list_id");
        payload["parent_id"] = _remoteIds[todoId];
        payload["tags"] = TagArray(subtask.AppleTags);
        subtask.Id = Create(payload);
        if (subtask.IsDone) UpdateSubtask(subtask);
        RefreshBaseline();
    }
    public override void UpdateSubtask(SubtaskItem subtask)
    {
        Update(subtask.Id, subtask.Title, subtask.Note, subtask.DueAt, subtask.IsDone, null, null, subtask.AppleTags);
        RefreshBaseline();
    }
    public override void DeleteSubtask(long id)
    {
        Remove(id);
        RefreshBaseline();
    }

    public override bool MoveToList(TodoItem item, string targetListId) =>
        MoveToListCoreAsync(item, targetListId, CancellationToken.None).GetAwaiter().GetResult();

    public override Task<bool> MoveToListAsync(TodoItem item, string targetListId, CancellationToken token = default) =>
        MoveToListCoreAsync(item, targetListId, token);

    private async Task<bool> MoveToListCoreAsync(TodoItem item, string targetListId, CancellationToken token)
    {
        if (item.CloudListId == targetListId || !_remoteIds.TryGetValue(item.Id, out var remoteId))
        {
            return false;
        }

        var listRows = await service.CallAsync("lists", null, token).ConfigureAwait(false) as JsonArray ?? new();
        var target = listRows.OfType<JsonObject>().FirstOrDefault(list =>
            !Flag(list, "is_group") && Text(list, "id") == targetListId)
            ?? throw new InvalidOperationException("目标提醒列表已不存在。");
        var response = await service.CallAsync("update_reminder", new JsonObject
        {
            ["id"] = remoteId,
            ["list_id"] = Text(target, "id"),
        }, token).ConfigureAwait(false) as JsonObject ?? throw new InvalidOperationException("iCloud 未返回迁移后的提醒事项。");
        Remember(Text(response, "id").Length > 0 ? Text(response, "id") : remoteId, response);
        return true;
    }

    public override void UpdateOrders(IEnumerable<TodoItem> items) =>
        UpdateOrdersCoreAsync(items, CancellationToken.None).GetAwaiter().GetResult();

    public override Task UpdateOrdersAsync(IEnumerable<TodoItem> items, CancellationToken token = default) =>
        UpdateOrdersCoreAsync(items, token);

    private async Task UpdateOrdersCoreAsync(IEnumerable<TodoItem> items, CancellationToken token)
    {
        var ordered = items.OrderBy(item => item.SortOrder).ToList();
        var listRows = await service.CallAsync("lists", null, token).ConfigureAwait(false) as JsonArray ?? new();
        var lists = listRows.OfType<JsonObject>()
            .Select(list => (
                List: list,
                Id: Text(list, "id"),
                Current: (list["reminder_ids"] as JsonArray ?? new JsonArray())
                    .Select(id => id?.ToString())
                    .OfType<string>()
                    .Select(Bare)
                    .ToList()))
            .Where(entry => !Flag(entry.List, "is_group") && entry.Id.Length > 0)
            .ToList();
        if (lists.Count == 0)
        {
            return;
        }

        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in lists.SelectMany(entry => entry.Current))
        {
            positions.TryAdd(id, positions.Count);
        }

        var families = new Dictionary<long, List<string>>();
        var managedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in ordered)
        {
            if (!_remoteIds.TryGetValue(item.Id, out var remoteId))
            {
                continue;
            }

            var family = RemoteFamily(Bare(remoteId), positions);
            if (family.Count == 0)
            {
                continue;
            }

            families[item.Id] = family;
            managedIds.UnionWith(family);
        }

        var changed = false;
        foreach (var entry in lists)
        {
            var desired = ordered
                .Where(item => item.CloudListId == entry.Id && families.ContainsKey(item.Id))
                .SelectMany(item => families[item.Id])
                .ToList();
            var next = CloudListOrder.Compose(entry.Current, desired, managedIds);
            if (next.SequenceEqual(entry.Current, StringComparer.Ordinal))
            {
                continue;
            }

            await service.CallAsync("reorder_reminders", new JsonObject
            {
                ["list_id"] = entry.Id,
                ["ids"] = new JsonArray(next.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            }, token).ConfigureAwait(false);
            changed = true;
        }

        if (changed)
        {
            await RefreshBaselineAsync(token).ConfigureAwait(false);
        }
    }
    public override void DeleteCompleted(IReadOnlySet<long> ids)
    {
        foreach (var item in GetAll().Where(item => item.IsDone && ids.Contains(item.Id)))
        {
            Remove(item.Id);
        }
        RefreshBaseline();
    }

    private List<string> RemoteFamily(string rootId, IReadOnlyDictionary<string, int> positions)
    {
        if (rootId.StartsWith("local/", StringComparison.Ordinal))
        {
            return new List<string>();
        }

        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (localId, remoteId) in _remoteIds)
        {
            var id = Bare(remoteId);
            if (id.Length == 0 || id.StartsWith("local/", StringComparison.Ordinal) || parents.ContainsKey(id))
            {
                continue;
            }

            var parentId = _snapshots.TryGetValue(localId, out var row) ? Bare(Text(row, "parent_id")) : string.Empty;
            parents[id] = parentId;
        }

        return parents.Keys
            .Where(id => IsInFamily(id, rootId, parents))
            .OrderBy(id => positions.TryGetValue(id, out var position) ? position : int.MaxValue)
            .ThenBy(id => id == rootId ? 0 : 1)
            .ThenBy(id => id, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsInFamily(string id, string rootId, IReadOnlyDictionary<string, string> parents)
    {
        var current = id;
        for (var depth = 0; depth <= parents.Count; depth++)
        {
            if (current == rootId)
            {
                return true;
            }

            if (!parents.TryGetValue(current, out var parentId) || parentId.Length == 0)
            {
                return false;
            }

            current = parentId;
        }

        return false;
    }

    private long Create(JsonObject payload)
    {
        var row = Call("create_reminder", payload) as JsonObject ?? throw new InvalidOperationException("iCloud 未返回新提醒事项。");
        return Remember(Text(row, "id"), row);
    }

    private long Remember(string id, JsonObject row)
    {
        if (!_localIds.TryGetValue(id, out var key)) _localIds[id] = key = ++_next;
        _remoteIds[key] = id;
        _snapshots[key] = row;
        return key;
    }

    private void Remove(long id)
    {
        if (_remoteIds.TryGetValue(id, out var remote)) Call("delete_reminder", new JsonObject { ["id"] = remote });
    }

    private void Update(long id, string title, string note, DateTime? due, bool done, bool? flagged,
        TodoRecurrence? repeat, IReadOnlyList<string>? tags = null)
    {
        if (!_snapshots.TryGetValue(id, out var previous)) return;
        var patch = Fields(title, note, due, done, flagged, repeat, previous);
        if (tags is not null && !ReadTags(previous).SequenceEqual(tags, StringComparer.OrdinalIgnoreCase))
        {
            patch["tags"] = TagArray(tags);
        }
        if (patch.Count == 0) return;
        patch["id"] = _remoteIds[id];
        if (Call("update_reminder", patch) is JsonObject row) Remember(Text(row, "id"), row);
    }

    private static JsonObject Fields(string title, string note, DateTime? due, bool done, bool? flagged, TodoRecurrence? repeat, JsonObject? old)
    {
        var patch = new JsonObject();
        if (old is null || title != Text(old, "title")) patch["title"] = title;
        if (old is null || note != Text(old, "description")) patch["description"] = note;
        if (old is null || done != Flag(old, "completed")) patch["completed"] = done;
        if (flagged.HasValue && (old is null || flagged != Flag(old, "flagged"))) patch["flagged"] = flagged.Value;
        if (old is null || due != Date(old, "due_date"))
        {
            patch["due_date"] = due?.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            patch["all_day"] = false;
        }
        if (repeat is { } rule && rule != Repeat(old) && (old?["recurrence"] is not JsonObject existing || existing["supported"]?.GetValue<bool>() != false))
            patch["recurrence"] = rule == TodoRecurrence.None ? null : new JsonObject { ["frequency"] = (int)rule, ["interval"] = 1 };
        return patch;
    }

    private JsonNode? Call(string method, JsonObject? query = null) => service.CallAsync(method, query).GetAwaiter().GetResult();
    internal static string Text(JsonObject? row, string key) => row?[key]?.ToString() ?? string.Empty;
    private static IReadOnlyList<string> ReadTags(JsonObject row) =>
        row["tags"] is JsonArray tags
            ? tags.Select(tag => tag?.ToString() ?? string.Empty).ToArray()
            : Array.Empty<string>();
    private static JsonArray TagArray(IEnumerable<string> tags) =>
        new(tags.Select(tag => (JsonNode?)JsonValue.Create(tag)).ToArray());
    private static bool Flag(JsonObject row, string key) => row[key]?.GetValue<bool>() == true;
    private static DateTime? Date(JsonObject row, string key) => DateTimeOffset.TryParse(Text(row, key), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.LocalDateTime : null;
    private static TodoRecurrence Repeat(JsonObject? row) => row?["recurrence"] is JsonObject repeat && int.TryParse(Text(repeat, "frequency"), out var value) && value is >= 1 and <= 3 ? (TodoRecurrence)value : TodoRecurrence.None;
    private static string Bare(string id) => id.StartsWith("Reminder/", StringComparison.Ordinal) ? id["Reminder/".Length..] : id;

    private async Task RefreshBaselineAsync(CancellationToken token)
    {
        var query = new JsonObject { ["include_completed"] = true, ["limit"] = 10000 };
        if (SelectedList is not null) query["list_id"] = SelectedList;
        var raw = await service.CallAsync("reminders", query, token).ConfigureAwait(false) as JsonArray ?? new();
        var lists = await service.CallAsync("lists", null, token).ConfigureAwait(false) as JsonArray ?? new();
        _lastRead = raw.ToJsonString() + lists.ToJsonString();
    }

    private void RefreshBaseline() => _lastRead = ReadRecords().ToJsonString() + Lists.ToJsonString();
}
