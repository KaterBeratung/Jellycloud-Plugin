// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed record ArrEvent(string Service, string Media, int Tmdb, string State);
internal sealed record ArrRow(string Service, string Media, int Tmdb, string State, long At);

/// Radarr and Sonarr report through their "Connect" webhooks. The plugin keeps the latest state per title for administrators and
/// tells the account that requested the title through Seerr when a download needs attention. This part never calls Radarr or
/// Sonarr; reading their queue is the separate, optional connection in `ArrQueueStore.cs`.
internal sealed partial class DeviceStore
{
    /// Reads a Connect payload. Null: nothing worth keeping (test, rename, health, unknown event, no TMDB id).
    internal static ArrEvent? ParseArr(string service, JsonElement payload)
    {
        if (service is not ("radarr" or "sonarr") || payload.ValueKind != JsonValueKind.Object) return null;
        static string? Text(JsonElement parent, string key) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var state = Text(payload, "eventType") switch {
            "Grab" => "grabbed", "Download" => "imported", "ManualInteractionRequired" => "attention", _ => null
        };
        if (state == null || !payload.TryGetProperty(service == "radarr" ? "movie" : "series", out var title) ||
            title.ValueKind != JsonValueKind.Object || !title.TryGetProperty("tmdbId", out var id) ||
            id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var tmdb) || tmdb <= 0) return null;
        return new(service, service == "radarr" ? "movie" : "tv", tmdb, state);
    }

    /// The seasons a Seerr webhook names: `extra` holds `{ "name": "Requested Seasons", "value": "1, 2" }` when the template
    /// contains the key `{{extra}}` (Seerr, `server/entity/MediaRequest.ts` and `agents/webhook.ts`). Stored as ",1,2,".
    /// Null: the payload does not name them; then "first episodes" is never told for this request.
    internal static string? ParseSeasons(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("extra", out var extra) ||
            extra.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in extra.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != "Requested Seasons" ||
                !entry.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String) continue;
            var numbers = new SortedSet<int>();
            foreach (var part in value.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length > 4 || !part.All(char.IsAsciiDigit) || !int.TryParse(part, out var number)) return null;
                numbers.Add(number);
            }
            return numbers.Count is 0 or > 200 ? null : "," + string.Join(',', numbers) + ",";
        }
        return null;
    }

    /// A Seerr request names who asked for a title; that account is the only one told about its download and its first
    /// episodes. A further request for the same title while the earlier one is open adds its seasons; after Seerr closed the
    /// earlier one (available, declined) it starts over.
    internal void RememberRequest(Guid owner, string media, int tmdb, long now, string? seasons = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO requests(owner,media,tmdb,at,seasons,partial,closed) VALUES($u,$m,$t,$now,$s,0,0)
            ON CONFLICT(owner,media,tmdb) DO UPDATE SET at=$now,
              seasons=CASE WHEN closed=1 OR seasons IS NULL OR $s IS NULL THEN $s ELSE seasons || substr($s,2) END,
              partial=CASE WHEN closed=1 THEN 0 ELSE partial END, closed=0
            """;
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$m", media);
        cmd.Parameters.AddWithValue("$t", tmdb);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$s", (object?)seasons ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// Seerr reported the request as available or declined: nothing is told about its download or its first episodes any more,
    /// and a "first episodes" message that still waits is dropped, so it cannot arrive after "available".
    internal void CloseRequest(Guid owner, string media, int tmdb)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE requests SET closed=1 WHERE owner=$u AND media=$m AND tmdb=$t;
            DELETE FROM deliveries WHERE status='queued' AND kind='partial' AND media=$m AND tmdb=$t
              AND binding IN (SELECT binding FROM devices WHERE owner=$u);
            """;
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$m", media);
        cmd.Parameters.AddWithValue("$t", tmdb);
        cmd.ExecuteNonQuery();
    }

    /// An episode of this season arrived in the library. Returns the accounts whose open request of the last 30 days names the
    /// season, has not been told yet and for which `allowed` holds (the account exists, is enabled and may see the episode),
    /// and marks exactly those as told: at most one "first episodes" per request. Requests without known seasons are left out
    /// on purpose. An account that may not see this episode stays untold, so a later episode it may see still counts.
    internal List<Guid> FirstEpisodes(int tmdb, int season, long now, Func<Guid, bool> allowed)
    {
        var result = new List<Guid>();
        if (tmdb <= 0 || season is < 0 or > 9999) return result;
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT owner FROM requests WHERE media='tv' AND tmdb=$t AND closed=0 AND partial=0 AND at>$now-2592000
              AND seasons LIKE $s
            """;
        cmd.Parameters.AddWithValue("$t", tmdb);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$s", FormattableString.Invariant($"%,{season},%"));
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
                if (Guid.TryParse(rows.GetString(0), out var owner) && allowed(owner)) result.Add(owner);
        cmd.CommandText = "UPDATE requests SET partial=1 WHERE owner=$u AND media='tv' AND tmdb=$t";
        var who = cmd.Parameters.Add("$u", Microsoft.Data.Sqlite.SqliteType.Text);
        foreach (var owner in result)
        {
            who.Value = owner.ToString("N");
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return result;
    }

    /// Stores the state and returns the accounts to notify: only for "attention", only requesters of the last 30 days whose
    /// request Seerr has not closed (no "failed" for an upgrade after "available").
    internal List<Guid> RecordArr(ArrEvent e, long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO arr_events(service,media,tmdb,state,at) VALUES($s,$m,$t,$state,$now)
            ON CONFLICT(service,media,tmdb) DO UPDATE SET state=$state, at=$now
            """;
        cmd.Parameters.AddWithValue("$s", e.Service);
        cmd.Parameters.AddWithValue("$m", e.Media);
        cmd.Parameters.AddWithValue("$t", e.Tmdb);
        cmd.Parameters.AddWithValue("$state", e.State);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
        var result = new List<Guid>();
        if (e.State != "attention") return result;
        cmd.CommandText = "SELECT owner FROM requests WHERE media=$m AND tmdb=$t AND closed=0 AND at>$now-2592000";
        using var rows = cmd.ExecuteReader();
        while (rows.Read()) result.Add(Guid.Parse(rows.GetString(0)));
        return result;
    }

    internal List<ArrRow> ArrEvents(int limit = 50)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT service,media,tmdb,state,at FROM arr_events ORDER BY at DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$n", Math.Clamp(limit, 1, 200));
        using var rows = cmd.ExecuteReader();
        var result = new List<ArrRow>();
        while (rows.Read()) result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetInt32(2), rows.GetString(3), rows.GetInt64(4)));
        return result;
    }

    internal void PruneArr(long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            DELETE FROM requests WHERE at<=$now-2592000; DELETE FROM arr_events WHERE at<=$now-1209600;
            DELETE FROM arr_queue WHERE updated<=$now-86400; DELETE FROM activities WHERE validUntil<=$now
            """;
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
    }
}
