using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed class CloudKit(
    AppleAuth auth,
    string container = "com.apple.reminders",
    JsonNode? zone = null)
{
    private readonly JsonNode recordZone = zone ?? Zone;
    private static readonly TimeSpan[] ChangeRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
    private static readonly double[] BusyWriteRetryDelays = [0.5, 2];
    private const double MaxInlineRetrySeconds = 10;
    internal static JsonNode Zone => J.Node(new { zoneName = "Reminders", ownerRecordName = "_defaultOwner", zoneType = "REGULAR_CUSTOM_ZONE" });
    internal static JsonNode? Field(JsonNode r, string name) => r["fields"]?[name]?["value"];
    internal static string? Text(JsonNode r, string name)
    {
        var value = Field(r, name); if (value is not JsonValue v || !v.TryGetValue<string>(out var s)) return null;
        if (r["fields"]?[name].Text("type") != "ENCRYPTED_BYTES") return s;
        try { return new UTF8Encoding(false, true).GetString(Convert.FromBase64String(s)); } catch (Exception e) when (e is FormatException or DecoderFallbackException) { return null; }
    }
    internal static long Int(JsonNode r, string name) => r["fields"]?[name].Number("value") ?? 0;
    internal static JsonNode String(string value) => J.Node(new { type = "STRING", value });
    // Apple's Reminders UI stores hashtag names as encrypted string fields.
    internal static JsonNode EncryptedString(string value) => J.Node(new { type = "STRING", value, isEncrypted = true });
    internal static JsonNode Number(long value) => J.Node(new { type = "INT64", value });
    internal static JsonNode Timestamp(long? value) => J.Node(new { type = "TIMESTAMP", value });
    internal static JsonNode Reference(string name) => J.Node(new { type = "REFERENCE", value = new { recordName = name, action = "VALIDATE" } });
    internal static JsonNode Operation(string kind, string name, string? tag, JsonObject fields, string type = "Reminder", string? parent = null)
    {
        var record = new JsonObject { ["recordName"] = name, ["recordType"] = type, ["fields"] = fields };
        // A reminder's list reference and CloudKit hierarchy move together.
        parent ??= type == "Reminder" ? fields["List"]?["value"].Text("recordName") : null;
        if (parent is not null) record["parent"] = J.Node(new { recordName = parent });
        if (tag is not null) record["recordChangeTag"] = tag;
        return new JsonObject { ["operationType"] = kind, ["record"] = record };
    }
    internal static JsonNode ResolutionTokens(IEnumerable<string> names, JsonNode? record = null)
    {
        var map = J.Parse(record is null ? null : Text(record, "ResolutionTokenMap"))?["map"]?.DeepClone() as JsonObject ?? new();
        foreach (var name in names.Distinct()) map[name] = J.Node(new { counter = map[name].Number("counter") + 1, modificationTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - 978307200, replicaID = Guid.NewGuid().ToString().ToUpperInvariant() });
        return String(new JsonObject { ["map"] = map }.ToJsonString());
    }
    internal static bool IsZoneBusy(string? code) => code is "TRY_AGAIN_LATER" or "ZONE_BUSY";
    internal static CoreException ZoneBusy(string detail, double retryAfter = 0) =>
        new CoreException("NETWORK", "iCloud is temporarily busy. Unsynced changes will be retried.", detail)
            { ZoneBusyRetryAfterSeconds = retryAfter }.WithPresentation("ErrorICloudUnavailableWillRetry");

    private static void Reject(IEnumerable<JsonNode?> items, double headerRetryAfter = 0)
    {
        var errors = items.Where(item => item.Text("serverErrorCode") is not null).ToArray();
        var error = errors.FirstOrDefault(item => item.Text("serverErrorCode") != "ATOMIC_ERROR") ?? errors.FirstOrDefault();
        if (error is null) return;
        var code = error.Text("serverErrorCode");
        if (IsZoneBusy(code))
        {
            var retryAfter = headerRetryAfter;
            if (error["retryAfter"] is JsonValue value && value.TryGetValue<double>(out var seconds) && double.IsFinite(seconds))
                retryAfter = Math.Max(retryAfter, seconds);
            throw ZoneBusy(code!, retryAfter);
        }
        if (code is "CONFLICT" or "SERVER_RECORD_CHANGED") throw new CoreException("CONFLICT", "This reminder changed on another device while you were editing it.", (error["serverRecord"] as JsonObject ?? error).ToJsonString()).WithPresentation("ErrorReminderEditConflict");
        if (code is "AUTHENTICATION_FAILED" or "AUTHENTICATION_REQUIRED") throw new CoreException("AUTH_REQUIRED", "Your iCloud session expired.").WithPresentation("ErrorICloudSessionExpired");
        if (code is "UNKNOWN_ITEM" or "NOT_FOUND" or "INVALID_ARGUMENTS" or "ACCESS_DENIED" or "PERMISSION_FAILURE" or "VALIDATION_FAILED" or "ZONE_NOT_FOUND" or "QUOTA_EXCEEDED")
            throw new CoreException("OPERATION_REJECTED", "iCloud refused a reminder operation. Review unsynced changes under Sync & storage in Settings.", code + ": " + error.Text("reason")).WithPresentation("ErrorReminderOperationRefused");
        // Keep transient/unknown service failures retryable, including during
        // restoration. They do not establish a rejected local edit.
        throw new CoreException("NETWORK", "iCloud rejected a reminder operation", code + ": " + error.Text("reason")).WithPresentation("ErrorReminderOperationRejected");
    }
    private static double RetryAfterSeconds(AppleAuth.Response response)
    {
        if (!response.Headers.TryGetValue("Retry-After", out var text) || !RetryConditionHeaderValue.TryParse(text, out var header)) return 0;
        var wait = header.Delta ?? header.Date - DateTimeOffset.UtcNow ?? TimeSpan.Zero;
        return Math.Max(0, wait.TotalSeconds);
    }
    private async Task<JsonNode> Post(string operation, JsonNode body, CancellationToken token)
    {
        static string? ServiceUrl(JsonNode? service) => service is JsonValue value && value.TryGetValue<string>(out var url) ? url : service.Text("url");
        var services = auth.State["webservices"]; var raw = ServiceUrl(services?["ckdatabasews"]) ?? ServiceUrl(services?["reminders"]) ?? throw new CoreException("ERROR", "This iCloud session did not expose the Reminders service").WithPresentation("ErrorRemindersServiceUnavailable");
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !auth.Region.IsCloudKitUri(uri)) throw new CoreException("ERROR", "iCloud returned an unsafe service URL").WithPresentation("ErrorUnsafeICloudServiceUrl");
        var url = uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + $"/database/1/{container}/production/private/" + operation + "?" + auth.Query + "&remapEnums=true&getCurrentSyncToken=true";
        var response = await auth.SendAsync(auth.Request(HttpMethod.Post, url, body, false), 32 * 1024 * 1024, token);
        var result = J.Parse(response.Text) as JsonObject;
        var zones = result.Array("zones");
        var statuses = new JsonNode?[] { result }.Concat(result.Array("records"))
            .Concat(zones).Concat(zones.SelectMany(zone => zone.Array("records")));
        foreach (var status in statuses)
            if (status.Text("serverErrorCode") is { } code) auth.ReportCloudKitError(operation, code);
        if (response.Status is < 200 or >= 300)
        {
            if (response.Text.Contains("termsUpdateNeeded")) throw new CoreException("TERMS_REQUIRED", "Apple requires you to accept updated iCloud terms.").WithPresentation("ErrorUpdatedICloudTermsRequired");
            if (response.Status is 401 or 403 or 421) throw new CoreException("AUTH_REQUIRED", "Your iCloud session expired.").WithPresentation("ErrorICloudSessionExpired");
            if (response.Status == 409 || IsZoneBusy(result.Text("serverErrorCode")))
                Reject(statuses, RetryAfterSeconds(response));
            if (response.Status is >= 400 and < 500 && response.Status != 429)
                throw new CoreException("ERROR", $"iCloud rejected the sync request (HTTP {response.Status}).", AppleAuth.Detail(result)).WithPresentation("ErrorSyncRequestRejected", response.Status);
            throw CoreException.Unreachable($"HTTP {response.Status}: {AppleAuth.Detail(result)}",
                canRetryRead: !response.HasRetryAfter && response.Status is 500 or 502 or 503 or 504);
        }
        if (result is null) throw new CoreException("ERROR", "Invalid CloudKit response").WithPresentation("ErrorInvalidCloudKitResponse");
        Reject(operation == "records/modify" ? statuses : [result], RetryAfterSeconds(response));
        return result;
    }
    private static void Advance(HashSet<string> seen, string? next)
    {
        if (string.IsNullOrEmpty(next) || seen.Count >= 1000 || !seen.Add(next)) throw new CoreException("ERROR", "iCloud pagination stopped advancing or exceeded 1,000 pages").WithPresentation("ErrorICloudPaginationLimit");
    }
    public async Task<JsonArray> Query(string type, JsonArray filters, CancellationToken token)
    {
        var records = new JsonArray(); var seen = new HashSet<string>(); string? marker = null;
        while (true)
        {
            var body = new JsonObject { ["query"] = new JsonObject { ["recordType"] = type, ["filterBy"] = filters.DeepClone() }, ["zoneID"] = recordZone.DeepClone(), ["resultsLimit"] = 200 };
            if (marker is not null) body["continuationMarker"] = marker;
            var response = await Post("records/query", body, token); var items = response.Array("records"); Reject(items);
            foreach (var r in items) if (r?["recordName"] is not null) records.Add(r.DeepClone());
            marker = response.Text("continuationMarker"); if (marker is null) return records; Advance(seen, marker);
        }
    }
    public async Task<(JsonArray Records, string? Cursor)> Changes(string? cursor, string[] types, CancellationToken token)
    {
        var records = new JsonArray(); var marker = cursor; var seen = new HashSet<string>(); if (cursor is not null) seen.Add(cursor);
        var retries = 0;
        while (true)
        {
            var zone = new JsonObject { ["zoneID"] = recordZone.DeepClone(), ["desiredRecordTypes"] = new JsonArray(types.Select(t => JsonValue.Create(t)).ToArray()) };
            if (types.Length == 0) zone["desiredKeys"] = new JsonArray(); if (marker is not null) zone["syncToken"] = marker;
            JsonNode response;
            try { response = await Post("changes/zone", new JsonObject { ["zones"] = new JsonArray(zone), ["resultsLimit"] = 200 }, token); }
            catch (CoreException error) when (error.CanRetryRead && retries < ChangeRetryDelays.Length)
            {
                // The network can still be coming back after sleep. Retry the same
                // read with one retry budget across all pages, never replay a write.
                await Task.Delay(ChangeRetryDelays[retries++], token);
                continue;
            }
            var page = response.Array("zones").FirstOrDefault() ?? response; Reject([page]); var items = page["records"] as JsonArray ?? page.Array("changes"); Reject(items);
            foreach (var r in items) records.Add(r?.DeepClone());
            var next = page.Text("syncToken") ?? page.Text("continuationMarker"); if (page.Flag("moreComing")) Advance(seen, next); marker = next ?? marker;
            if (!page.Flag("moreComing")) return (records, marker);
        }
    }
    public async Task<string?> Cursor(CancellationToken token)
    {
        var response = await Post("records/query", new JsonObject { ["query"] = J.Node(new { recordType = "reminderList" }), ["zoneID"] = recordZone.DeepClone(), ["resultsLimit"] = 1 }, token); Reject([response]);
        return response.Text("syncToken") is { Length: > 0 } cursor ? cursor : (await Changes(null, [], token)).Cursor;
    }
    public async Task CheckAccess(CancellationToken token)
    {
        // Validate access without writes or downloading the full change history.
        var response = await Post("records/query", new JsonObject { ["query"] = J.Node(new { recordType = "reminderList" }), ["zoneID"] = recordZone.DeepClone(), ["resultsLimit"] = 1 }, token);
        Reject([response]); Reject(response.Array("records"));
    }
    public async Task<JsonArray> Lookup(string id, CancellationToken token)
    {
        var response = await Post("records/lookup", new JsonObject { ["records"] = new JsonArray(J.Node(new { recordName = id })), ["zoneID"] = recordZone.DeepClone() }, token); var rows = response.Array("records"); Reject(rows); return rows;
    }
    public async Task<JsonArray> LookupMany(IEnumerable<string> ids, CancellationToken token, bool allowMissing = false, bool requireAcknowledgement = false)
    {
        var requested = ids.Distinct().ToArray();
        var response = await Post("records/lookup", new JsonObject { ["records"] = new JsonArray(requested.Select(id => J.Node(new { recordName = id })).ToArray()), ["zoneID"] = recordZone.DeepClone() }, token);
        var rows = response.Array("records");
        if (requireAcknowledgement && requested.Any(id => !rows.Any(row => row.Text("recordName") == id)))
            throw new CoreException("NETWORK", "iCloud did not return every requested reminder. No local changes were discarded.").WithPresentation("ErrorDiscardRemindersMissing");
        // Web Services reports NOT_FOUND; some responses use the native error
        // name UNKNOWN_ITEM. Only optional per-record misses are expected here.
        var found = new JsonArray(rows.Where(r => !allowMissing || r.Text("serverErrorCode") is not ("NOT_FOUND" or "UNKNOWN_ITEM")).Select(r => r?.DeepClone()).ToArray());
        Reject(found); return found;
    }
    public async Task<JsonArray> Modify(JsonNode operation, CancellationToken token)
    {
        var operations = operation as JsonArray ?? new JsonArray(operation);
        var body = new JsonObject { ["operations"] = operations, ["zoneID"] = recordZone.DeepClone(), ["atomic"] = true };
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var rows = (await Post("records/modify", body, token)).Array("records");
                if (operations.Any(op => !rows.Any(r => r.Text("recordName") == op?["record"].Text("recordName"))))
                    throw new CoreException("NETWORK", "iCloud did not acknowledge every changed record. The operation will be retried.").WithPresentation("ErrorICloudAcknowledgmentIncomplete");
                return rows;
            }
            catch (CoreException error) when (attempt < BusyWriteRetryDelays.Length && error.ZoneBusyRetryAfterSeconds is >= 0 and <= MaxInlineRetrySeconds)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(BusyWriteRetryDelays[attempt], error.ZoneBusyRetryAfterSeconds.GetValueOrDefault())), token);
            }
        }
    }

    public async Task<JsonNode> ListZones(CancellationToken token) =>
        await Post("zones/list", new JsonObject(), token).ConfigureAwait(false);
}
