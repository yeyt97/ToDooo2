using System.Text.Json.Nodes;

namespace Reminders.Core;

internal sealed class SyncEngine(Cache cache, ICloudClient client, SemaphoreSlim clientGate, Action<string, JsonNode> emit)
{
    // Refresh existing reminders whose floating due times were read as instants.
    private const string ReadProtocolVersion = "6";
    private const int MaxParallelUploads = 4;
    private readonly SemaphoreSlim serial = new(1, 1);
    private long requested, completed;
    private int fullRequested;
    public bool Running => serial.CurrentCount == 0;
    private async Task<T> WithClient<T>(Func<Task<T>> action, CancellationToken token)
    {
        await clientGate.WaitAsync(token); try { return await action(); } finally { clientGate.Release(); }
    }
    private void Progress(string key, string message, int processed = 0, int total = 0) =>
        emit("sync_progress", J.Node(new { message, processed, total, presentation = new PresentationMessage(key) }));
    public async Task<JsonNode> Sync(bool full, CancellationToken token)
    {
        if (full) Interlocked.Exchange(ref fullRequested, 1); var ticket = Interlocked.Increment(ref requested);
        await serial.WaitAsync(token);
        try
        {
            if (Interlocked.Read(ref completed) >= ticket) return J.Node(new { coalesced = true });
            // Announce before Push: queued edits can spend most of a sync in the
            // upload phase, and the shell must show the spinner from the start.
            emit("sync_started", J.Node(new { mode = full ? "full" : "delta", determinate = false }));
            while (true)
            {
                var generation = Interlocked.Read(ref requested); var force = Interlocked.Exchange(ref fullRequested, 0) != 0;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(10));
                try
                {
                    Progress("SyncProgressUploading", "Uploading queued changes...");
                    cache.RequeueLegacyBusyMoves();
                    var push = await Recover(() => Push(deadline.Token), deadline.Token);
                    var needsFull = force || cache.Meta("sync_cursor") is null || cache.Meta("cloudkit_read_protocol") != ReadProtocolVersion;
                    var pull = await Recover(() => Pull(needsFull, deadline.Token), deadline.Token);
                    Interlocked.Exchange(ref completed, generation);
                    if (push.Number("failed") > 0)
                    {
                        emit("sync_warning", push["error"]!.DeepClone());
                        return new JsonObject { ["push"] = push, ["pull"] = pull };
                    }
                    // An edit can arrive while the download is retrying. Let the
                    // next pass upload it unless the queue is actually blocked.
                    if (cache.PendingCount > 0 && cache.NextUpload(0) is null)
                    {
                        var warning = cache.NextUpload(0, includeDeferred: true) is not null ? CloudKit.ZoneBusy("")
                            : new CoreException("DEPENDENCY_PENDING", "Some subtasks are waiting for their parent tasks to sync. Review unsynced changes in Settings.").WithPresentation("ErrorSubtaskUploadAwaitingParent");
                        emit("sync_warning", warning.Body);
                        return new JsonObject { ["push"] = push, ["pull"] = pull };
                    }
                    if (Interlocked.Read(ref requested) == generation && cache.Pending(1).Count == 0)
                    {
                        if (cache.Conflicts.Count > 0) emit("sync_warning", new CoreException("CONFLICT", "Review the conflicting changes in Settings.").WithPresentation("ErrorSyncConflictNeedsReview").Body);
                        else emit("sync_finished", pull.DeepClone());
                        return new JsonObject { ["push"] = push, ["pull"] = pull };
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { if (force) Interlocked.Exchange(ref fullRequested, 1); throw new CoreException("NETWORK", "Sync timed out after 10 minutes. Cached reminders are available; try syncing again.").WithPresentation("ErrorSyncTimedOut"); }
                catch { if (force) Interlocked.Exchange(ref fullRequested, 1); throw; }
            }
        }
        finally { serial.Release(); }
    }
    private async Task<JsonNode> Recover(Func<Task<JsonNode>> operation, CancellationToken token)
    {
        try { return await operation(); }
        catch (CoreException ex) when (ex.Code == "AUTH_REQUIRED")
        {
            var restored = await WithClient(async () =>
            {
                if (client.PendingTwoFactor) throw new CoreException("2FA_REQUIRED", "Enter the verification code to finish signing in.").WithPresentation("ErrorVerificationCodeRequired");
                client.Invalidate(); var ok = await client.Restore(token); emit("auth_changed", client.Status);
                if (!ok && client.RestoreRetryable) throw new CoreException("NETWORK", "Couldn't reach iCloud. Sync will try again shortly.", client.RestoreDetail).WithPresentation("ErrorICloudUnavailableWillRetry");
                return ok;
            }, token);
            if (!restored) throw new CoreException("AUTH_REQUIRED", "Your iCloud session expired. Please sign in again.").WithPresentation("ErrorICloudSessionExpiredSignIn"); return await operation();
        }
    }
    private async Task<JsonNode> Pull(bool full, CancellationToken token)
    {
        var mode = full ? "full" : "delta";
        if (full) Progress("SyncProgressDownloadingAll", "Downloading reminders, lists, tags and repeat schedules...");
        else Progress("SyncProgressDownloadingChanges", "Downloading changed reminders...");
        // One paginated zone stream replaces N list queries and separate tag
        // history reads. Its cursor describes exactly the snapshot we apply.
        var (records, cursor) = await WithClient(() => client.Changes(full ? null : cache.Meta("sync_cursor"), token), token);
        void ReportSavedRecords(int count) => Progress("SyncProgressSaving", "Saving iCloud changes on this PC...", count, records.Count);
        if (records.Count > 0) ReportSavedRecords(0);
        cache.ApplyRecords(records, full, ReportSavedRecords);
        if (cursor is not null) cache.SetMeta("sync_cursor", cursor);
        if (full) cache.SetMeta("last_full_sync", TimeUtil.Now);
        cache.SetMeta("last_sync", TimeUtil.Now);
        if (full) cache.SetMeta("cloudkit_read_protocol", ReadProtocolVersion);
        await WithClient(() => { client.Persist(); return Task.FromResult(true); }, token);
        if (records.Count > 0) ReportSavedRecords(records.Count);
        var result = full ? J.Node(new { mode, records = records.Count }) : J.Node(new { mode, updated = records.Count });
        emit("sync_downloaded", result.DeepClone());
        return result;
    }
    private sealed record UploadOutcome(int Pushed, int Conflicts, bool Rejected, CoreException? Error);

    private async Task<JsonNode> Push(CancellationToken token)
    {
        var pushed = 0; var conflicts = 0; var failed = 0;
        var processed = 0;
        var attempted = new HashSet<long>();
        CoreException? rejected = null;
        while (processed < 100)
        {
            // NextUpload only returns queue heads: no earlier edit for the same
            // reminder and no unacknowledged parent creation for a subtask.
            // Picking a whole batch before awaiting keeps those guarantees while
            // letting independent reminders upload in parallel.
            var batch = new List<JsonObject>();
            long afterSeq = 0;
            while (batch.Count < MaxParallelUploads)
            {
                var next = cache.NextUpload(afterSeq);
                if (next is null)
                {
                    break;
                }

                var seq = next.Number("seq");
                afterSeq = seq;
                if (!attempted.Add(seq) || next is not JsonObject item)
                {
                    continue;
                }

                batch.Add(item);
            }

            if (batch.Count == 0)
            {
                break;
            }

            var outcomes = await Task.WhenAll(batch.Select(item => UploadOne(item, token)));
            foreach (var outcome in outcomes)
            {
                processed++;
                pushed += outcome.Pushed;
                conflicts += outcome.Conflicts;
                if (outcome.Rejected)
                {
                    failed++;
                    rejected ??= outcome.Error;
                }
            }
        }
        var result = J.Node(new { pushed, conflicts, failed });
        if (rejected is not null) result["error"] = rejected.Body;
        return result;
    }

    private async Task<UploadOutcome> UploadOne(JsonObject item, CancellationToken token)
    {
        var seq = item.Number("seq"); var id = item.Required("reminder_id"); var payload = J.Parse(item.Text("payload")) as JsonObject ?? new();
        // Upgrade already-queued completions before touching the network.
        // Their history identity must survive retries just like new edits.
        if (payload.Flag("completed") && payload.Text("completion_id") is null)
        {
            payload["completion_id"] = "Reminder/" + Guid.NewGuid().ToString().ToUpperInvariant();
            cache.Execute("UPDATE outbox SET payload=@p0 WHERE seq=@p1", payload.ToJsonString(), seq);
        }
        if (item.Text("op") == "update" && payload.ContainsKey("recurrence") && payload.Text("recurrence_id") is null)
        {
            payload["recurrence_id"] = Guid.NewGuid().ToString().ToUpperInvariant();
            cache.Execute("UPDATE outbox SET payload=@p0 WHERE seq=@p1", payload.ToJsonString(), seq);
        }
        try
        {
            JsonObject remote;
            if (item.Text("op") == "create") remote = await WithClient(() => client.Create(payload, token), token);
            else if (item.Text("op") == "tag") remote = await WithClient(() => client.AddTag(id, payload, item.Text("base_tag"), token), token);
            else if (item.Text("op") is "tags" or "repair_tags") remote = await WithClient(() => client.EditTags(id, payload, item.Text("base_tag"), token), token);
            else if (item.Text("op") is "update" or "delete") remote = await WithClient(() => client.Update(id, item.Text("op") == "delete" ? new() { ["deleted"] = true } : payload, item.Text("base_tag"), token), token);
            else { cache.Execute("DELETE FROM outbox WHERE seq=@p0", seq); return new UploadOutcome(0, 0, false, null); }
            if (item.Text("op") == "create") cache.ReplaceId(id, remote.Required("id"));
            cache.Acknowledge(seq, remote.Required("id"), remote.Text("change_tag")); cache.Upsert(remote);
            var savedRecords = (JsonArray)remote.Array("related_records").DeepClone();
            if (remote["cloud_record"] is JsonObject savedRecord) savedRecords.Add(savedRecord.DeepClone());
            if (savedRecords.Count > 0) cache.ApplyRecords(savedRecords);
            if (remote["completed_occurrence"] is JsonObject occurrence) cache.Upsert(occurrence);
            return new UploadOutcome(1, 0, false, null);
        }
        catch (CoreException ex) when (ex.Code == "CONFLICT")
        {
            var local = cache.Reminder(id) ?? new(); var remote = J.Parse(ex.Detail) ?? new JsonObject();
            local["recurrence_edit"] = payload.ContainsKey("recurrence");
            local["tags_edit"] = item.Text("op") is "tag" or "tags";
            if (remote["recordName"] is not null && remote["fields"] is JsonObject)
            {
                var tagRecords = remote["tag_records"]?.DeepClone();
                remote = ICloudClient.ToReminder(remote) ?? remote;
                if (tagRecords is not null)
                {
                    remote["tag_records"] = tagRecords;
                }
            }
            cache.Transaction(() =>
            {
                cache.Execute("INSERT INTO conflicts(reminder_id,local_json,remote_json,detected_at) VALUES(@p0,@p1,@p2,@p3)", id, local.ToJsonString(), remote.ToJsonString(), TimeUtil.Now);
                cache.Execute("DELETE FROM outbox WHERE seq=@p0", seq);
                if (remote["tag_records"] is JsonArray remoteTags && !cache.HasPendingTags(id))
                    cache.ReplaceTagsInTransaction(id, remoteTags);
                if (remote.Text("id") is not null && cache.Pending(10000).All(p => p.Text("reminder_id") != id)) { cache.Execute("UPDATE reminders SET dirty=0 WHERE id=@p0", id); cache.Upsert(remote); }
                return true;
            });
            emit("conflict", J.Node(new { reminder_id = id }));
            return new UploadOutcome(0, 1, false, null);
        }
        catch (CoreException ex)
        {
            var retryAt = ex.ZoneBusyRetryAfterSeconds is { } wait
                ? DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(wait, 5, 86400)).ToUnixTimeMilliseconds() : 0;
            cache.Execute("UPDATE outbox SET attempts=attempts+1,last_error=@p0,retry_at=@p1 WHERE seq=@p2", ex.Message, retryAt, seq); emit("push_failed", new JsonObject { ["reminder_id"] = id, ["error"] = ex.Body });
            // A record rejection is local to this queued change. Preserve
            // it and its dependent edits, and continue other reminders.
            // Authentication and transport errors still abort/recover.
            if (retryAt == 0 && ex.Code is not ("OPERATION_REJECTED" or "BAD_REQUEST")) throw;
            return new UploadOutcome(0, 0, true, ex);
        }
    }
}
