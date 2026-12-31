using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Reminders.Core;
using Xunit;

namespace ToDooo.Tests;

public sealed class ReminderMoveSyncTests : IAsyncDisposable
{
    private const string SourceList = "List/source";
    private const string DestinationList = "List/destination";
    private const string ReminderId = "Reminder/example";
    private const string OtherId = "Reminder/independent";
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"todooo-move-{Guid.NewGuid():N}");
    private readonly Cache cache;
    private readonly ICloudClient client;
    private readonly SemaphoreSlim clientGate = new(4, 4);
    private readonly ConcurrentDictionary<string, JsonObject> records = new();
    private readonly ConcurrentQueue<JsonNode> writes = new();
    private Func<JsonNode, HttpResponseMessage?>? rejectWrite;

    public ReminderMoveSyncTests()
    {
        foreach (var listId in new[] { SourceList, DestinationList })
            records[listId] = new JsonObject { ["recordName"] = listId, ["recordType"] = "List", ["fields"] = new JsonObject { ["Name"] = CloudKit.String(listId) } };
        foreach (var reminderId in new[] { ReminderId, OtherId })
            records[reminderId] = (JsonObject)J.Node(new
            {
                recordName = reminderId, recordType = "Reminder", recordChangeTag = "revision-1",
                fields = new { Title = CloudKit.String("Example"), List = CloudKit.Reference(SourceList) },
                parent = new { recordName = SourceList }
            });

        cache = new Cache(Path.Combine(directory, "cache.db"));
        cache.ApplyRecords(CloudRecords());
        var secrets = new SecretStore(new MemorySecrets());
        const string account = "test@example.invalid";
        secrets.Session(account, """{"session_token":"fake-session"}""");
        client = new ICloudClient(account, secrets, () => new FakeICloud(Respond));
    }

    [Theory]
    [InlineData(409, "TRY_AGAIN_LATER")]
    [InlineData(200, "ZONE_BUSY")]
    public async Task MoveRetriesAnExplicitZoneRefusal(int status, string code)
    {
        QueueMove();
        var attempts = 0;
        rejectWrite = _ => Interlocked.Increment(ref attempts) == 1 ? Refusal(status, code) : null;

        await RunSync();

        Assert.Equal(2, attempts);
        var sent = writes.ToArray();
        Assert.True(JsonNode.DeepEquals(sent[0], sent[1]));
        Assert.True(sent[0].Flag("atomic"));
        var record = sent[0]["operations"]![0]!["record"]!;
        Assert.Equal(ReminderId, record.Text("recordName"));
        Assert.Equal("revision-1", record.Text("recordChangeTag"));
        Assert.Equal(DestinationList, record["parent"].Text("recordName"));
        Assert.Equal(DestinationList, CloudKit.Field(record, "List").Text("recordName"));
        AssertMoved();
    }

    [Fact]
    public async Task BusyMoveHonorsBackoffWithoutBlockingAnotherReminder()
    {
        QueueMove();
        cache.Enqueue(OtherId, "update", new JsonObject { ["flagged"] = true }, "revision-1");
        rejectWrite = record => record.Text("recordName") == ReminderId
            ? Refusal(409, "TRY_AGAIN_LATER", retryAfter: 30, retryAfterHeader: "60") : null;

        var sync = await StartSync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var first = await sync.Sync(false, default);

        Assert.Equal(1, first["push"].Number("pushed"));
        Assert.Equal("NETWORK", first["push"]?["error"].Text("code"));
        Assert.Equal(2, writes.Count);
        Assert.Empty(cache.Conflicts);
        var deferred = Assert.Single(cache.Pending());
        Assert.Equal(ReminderId, deferred.Text("reminder_id"));
        Assert.True(deferred.Number("retry_at") >= now + 60_000);
        Assert.Equal(SourceList, ICloudClient.ToReminder(records[ReminderId]).Text("list_id"));
        Assert.Equal(DestinationList, cache.Reminder(ReminderId).Text("list_id"));
        Assert.True(cache.Reminder(OtherId).Flag("flagged"));

        await sync.Sync(false, default);
        Assert.Equal(2, writes.Count);

        cache.Execute("UPDATE outbox SET retry_at=0 WHERE reminder_id=@p0", ReminderId);
        rejectWrite = null;
        await sync.Sync(false, default);

        AssertMoved();
    }

    [Fact]
    public async Task ServerRecordChangedStillRequiresConflictReview()
    {
        QueueMove();
        rejectWrite = _ => Refusal(409, "SERVER_RECORD_CHANGED");

        await RunSync();

        Assert.Single(writes);
        Assert.Empty(cache.Pending());
        Assert.Equal("SERVER_RECORD_CHANGED", Assert.Single(cache.Conflicts)?["remote"].Text("serverErrorCode"));
    }

    [Fact]
    public async Task AWriteWithoutAcknowledgementIsNotReplayedInline()
    {
        QueueMove();
        rejectWrite = _ => Reply(200, """{"records":[]}""");

        var sync = await StartSync();
        var failure = await Assert.ThrowsAsync<CoreException>(() => sync.Sync(false, default));

        Assert.Equal("NETWORK", failure.Code);
        Assert.Single(writes);
        Assert.Single(cache.Pending());
        Assert.Empty(cache.Conflicts);
    }

    [Fact]
    public async Task LegacyFalseConflictIsRequeuedAndOnlyMovesTheReminder()
    {
        StoreLegacyConflict("TRY_AGAIN_LATER");

        var sync = await StartSync();
        await sync.Sync(false, default);
        await sync.Sync(false, default);

        AssertMoved();
        var fields = Assert.Single(writes)["operations"]![0]!["record"]!["fields"]!;
        Assert.Null(fields["TitleDocument"]);
        Assert.Null(fields["Completed"]);
    }

    [Theory]
    [InlineData("SERVER_RECORD_CHANGED", false, false)]
    [InlineData("TRY_AGAIN_LATER", true, false)]
    [InlineData("TRY_AGAIN_LATER", false, true)]
    public async Task LegacyRecoveryDoesNotReplayRealConflictsStaleRevisionsOrMixedEdits(string code, bool stale, bool mixed)
    {
        StoreLegacyConflict(code, mixed);
        if (stale)
        {
            records[ReminderId]["recordChangeTag"] = "new-remote-revision";
            cache.ApplyRecords(new JsonArray(records[ReminderId].DeepClone()));
        }

        await RunSync();

        Assert.Empty(writes);
        Assert.Empty(cache.Pending());
        Assert.Single(cache.Conflicts);
    }

    private void QueueMove()
    {
        var patch = new JsonObject { ["list_id"] = DestinationList };
        cache.Edit(ReminderId, patch);
        cache.Enqueue(ReminderId, "update", patch, "revision-1");
    }

    private void StoreLegacyConflict(string code, bool mixed = false)
    {
        var patch = new JsonObject { ["list_id"] = DestinationList };
        if (mixed) patch["title"] = "An unsynced title";
        cache.Edit(ReminderId, patch);
        cache.Execute("INSERT INTO conflicts(reminder_id,local_json,remote_json,detected_at) VALUES(@p0,@p1,@p2,@p3)",
            ReminderId, cache.Reminder(ReminderId)!.ToJsonString(), J.Node(new { serverErrorCode = code }).ToJsonString(), TimeUtil.Now);
    }

    private async Task<SyncEngine> StartSync()
    {
        Assert.True(await client.Restore(default));
        return new SyncEngine(cache, client, clientGate, (_, _) => { });
    }

    private async Task RunSync() => await (await StartSync()).Sync(false, default);

    private void AssertMoved()
    {
        Assert.Empty(cache.Pending());
        Assert.Empty(cache.Conflicts);
        Assert.Equal(DestinationList, cache.Reminder(ReminderId).Text("list_id"));
        Assert.Equal(0, cache.Reminder(ReminderId).Number("dirty"));
        Assert.Equal(DestinationList, ICloudClient.ToReminder(records[ReminderId]).Text("list_id"));
    }

    private JsonArray CloudRecords() => new(records.Values.Select(record => record.DeepClone()).ToArray());

    private HttpResponseMessage Respond(string path, JsonNode? body)
    {
        if (path.EndsWith("/accountLogin", StringComparison.Ordinal))
            return Reply(200, """{"dsInfo":{"appleId":"test@example.invalid","dsid":"1"},"webservices":{"ckdatabasews":{"url":"https://mock.icloud.com"}}}""");
        if (path.EndsWith("/changes/zone", StringComparison.Ordinal))
            return Reply(200, J.Node(new { zones = new[] { new { records = CloudRecords(), syncToken = "cursor" } } }).ToJsonString());
        if (path.EndsWith("/records/lookup", StringComparison.Ordinal))
            return Reply(200, J.Node(new { records = body.Array("records").Select(record => records[record!.Required("recordName")]).ToArray() }).ToJsonString());
        Assert.EndsWith("/records/modify", path);
        writes.Enqueue(body!);
        var change = Assert.Single(body.Array("operations"))!["record"]!;
        if (rejectWrite?.Invoke(change) is { } failure) return failure;
        var id = change.Required("recordName");
        var updated = (JsonObject)records[id].DeepClone();
        foreach (var (key, value) in change["fields"]!.AsObject()) updated["fields"]![key] = value?.DeepClone();
        if (change["parent"] is { } parent) updated["parent"] = parent.DeepClone();
        updated["recordChangeTag"] = "revision-2";
        records[id] = updated;
        return Reply(200, J.Node(new { records = new[] { updated } }).ToJsonString());
    }

    private static HttpResponseMessage Refusal(int status, string code, int retryAfter = 0, string? retryAfterHeader = null)
    {
        var error = J.Node(new { serverErrorCode = code, retryAfter });
        var response = Reply(status, (status == 200 ? J.Node(new { records = new[] { error } }) : error).ToJsonString());
        if (retryAfterHeader is not null) response.Headers.Add("Retry-After", retryAfterHeader);
        return response;
    }

    private static HttpResponseMessage Reply(int status, string json) => new((HttpStatusCode)status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        clientGate.Dispose();
        cache.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var name in new[] { "cache.db", "cache.db-wal", "cache.db-shm" }) File.Delete(Path.Combine(directory, name));
        Directory.Delete(directory);
        return ValueTask.CompletedTask;
    }

    private sealed class FakeICloud(Func<string, JsonNode?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request.RequestUri!.AbsolutePath, request.Content is null ? null : J.Parse(await request.Content.ReadAsStringAsync(cancellationToken)));
    }

    private sealed class MemorySecrets : ISecrets
    {
        private readonly Dictionary<(string Service, string Account), string> values = new();
        public string? Read(string service, string account) => values.GetValueOrDefault((service, account));
        public void Write(string service, string account, string value) => values[(service, account)] = value;
        public void Delete(string service, string account) => values.Remove((service, account));
    }
}
