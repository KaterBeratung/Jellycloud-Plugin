// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Concurrent;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed record StatisticsDay(long Day, string Kind, long Seconds, long Plays);
internal sealed record StatisticsConsent(bool Granted, int RetentionDays, bool Detail = false, int HistoryDays = 0);
/// What one playback was, for accounts that also agreed to the detail: title, device, client and how it was played.
internal sealed record PlayDetail(Guid Item, string Title, string? Series, int? Season, int? Episode, string Device, string Client, string Method);
internal sealed record StatisticsPlay(long At, string Kind, string Item, string Title, string? Series, int? Season, int? Episode,
    string Device, string Client, string Method, long Seconds);

/// Personal viewing statistics. Nothing is recorded for an account that has not consented. Stored are sums per day and kind
/// (movie, episode): no title, no device, no time of day. Withdrawing consent deletes the sums.
///
/// Since 0.6 an account can agree to the detail in a second, separate step: then each playback is also kept as one row with
/// title, device, client and method (Direct Play, Direct Stream, transcoding) for a shorter time of its own. Taking the second
/// consent back deletes those rows at once and keeps the sums. Only the account itself reads either.
internal sealed partial class DeviceStore
{
    internal const int MinRetention = 7, MaxRetention = 730, DefaultRetention = 90;
    internal static int Retention(int days) => Math.Clamp(days <= 0 ? DefaultRetention : days, MinRetention, MaxRetention);
    internal static long Day(long unixSeconds) => unixSeconds / 86400;
    internal static bool ValidKind(string kind) => kind is "movie" or "episode";
    internal const int MinHistory = 7, MaxHistory = 365, DefaultHistory = 30, MaxPlays = 500;
    internal static int History(int days) => Math.Clamp(days <= 0 ? DefaultHistory : days, MinHistory, MaxHistory);
    private static string Short(string? text, int length = 200) => (text ?? "").Length <= length ? text ?? "" : text![..length];

    /// How something was played, from what Jellyfin reports for the session. With transcoding information the video decides:
    /// video copied is "stream" (container or sound converted), video converted is "transcode". Without it the play method.
    internal static string Method(string? playMethod, bool? videoDirect, bool? audioDirect) => (videoDirect, audioDirect) switch
    {
        (false, _) => "transcode",
        (true, _) => "stream",
        _ => playMethod switch { "DirectPlay" => "direct", "DirectStream" => "stream", "Transcode" => "transcode", _ => "unknown" }
    };

    /// A playback that changed its method counts as the most demanding one it used.
    internal static string Worse(string a, string b)
    {
        static int Rank(string method) => method switch { "transcode" => 3, "stream" => 2, "direct" => 1, _ => 0 };
        return Rank(b) > Rank(a) ? b : a;
    }

    /// The account's choice; `limit` is the server's upper bound for the retention.
    internal StatisticsConsent Consent(Guid owner, int limit)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT retention, detail, history FROM statistics_consent WHERE owner=$u";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        limit = Retention(limit);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return new(false, limit, false, Math.Min(DefaultHistory, limit));
        var days = Math.Min(Retention(row.GetInt32(0)), limit);
        return new(true, days, row.GetInt64(1) != 0, Math.Min(History(row.GetInt32(2)), days));
    }

    /// `detail` is the second consent. Without it (and when the first is withdrawn) the rows of single playbacks are deleted.
    internal void SetConsent(Guid owner, bool granted, int retention, bool detail = false, int history = DefaultHistory)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = granted
            ? "INSERT INTO statistics_consent(owner,retention,detail,history) VALUES($u,$r,$d,$h) " +
              "ON CONFLICT(owner) DO UPDATE SET retention=$r, detail=$d, history=$h; " +
              "DELETE FROM statistics_plays WHERE owner=$u AND $d=0"
            : "DELETE FROM statistics_consent WHERE owner=$u; DELETE FROM statistics WHERE owner=$u; " +
              "DELETE FROM statistics_plays WHERE owner=$u";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$r", Retention(retention));
        cmd.Parameters.AddWithValue("$d", granted && detail ? 1 : 0);
        cmd.Parameters.AddWithValue("$h", History(history));
        cmd.ExecuteNonQuery();
    }

    /// Adds one finished playback to the day's sum, and with the second consent one row to the history. Returns false without
    /// consent or for anything that is not a real playback.
    internal bool Record(Guid owner, string kind, long seconds, long now, PlayDetail? detail = null)
    {
        if (!Sum(owner, kind, seconds, now)) return false;
        if (detail == null) return true;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO statistics_plays(owner,at,kind,item,title,series,season,episode,device,client,method,seconds)
            SELECT $u,$at,$k,$i,$t,$series,$season,$episode,$device,$client,$m,$s
            WHERE EXISTS (SELECT 1 FROM statistics_consent WHERE owner=$u AND detail=1)
            """;
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$at", now);
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$i", detail.Item.ToString("N"));
        cmd.Parameters.AddWithValue("$t", Short(detail.Title));
        cmd.Parameters.AddWithValue("$series", detail.Series is { Length: > 0 } series ? Short(series) : DBNull.Value);
        cmd.Parameters.AddWithValue("$season", detail.Season is { } season ? season : DBNull.Value);
        cmd.Parameters.AddWithValue("$episode", detail.Episode is { } episode ? episode : DBNull.Value);
        cmd.Parameters.AddWithValue("$device", Short(detail.Device, 64));
        cmd.Parameters.AddWithValue("$client", Short(detail.Client, 64));
        cmd.Parameters.AddWithValue("$m", detail.Method is "direct" or "stream" or "transcode" ? detail.Method : "unknown");
        cmd.Parameters.AddWithValue("$s", seconds);
        cmd.ExecuteNonQuery();
        return true;
    }

    /// The single playbacks of an account, newest first; empty without the second consent.
    internal List<StatisticsPlay> Plays(Guid owner, int limit, long now)
    {
        var consent = Consent(owner, limit);
        var result = new List<StatisticsPlay>();
        if (!consent.Granted || !consent.Detail) return result;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT at,kind,item,title,series,season,episode,device,client,method,seconds FROM statistics_plays
            WHERE owner=$u AND at>$from ORDER BY at DESC, id DESC LIMIT $max
            """;
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$from", now - consent.HistoryDays * 86400L);
        cmd.Parameters.AddWithValue("$max", MaxPlays);
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
            result.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
                rows.IsDBNull(4) ? null : rows.GetString(4), rows.IsDBNull(5) ? null : rows.GetInt32(5),
                rows.IsDBNull(6) ? null : rows.GetInt32(6), rows.GetString(7), rows.GetString(8), rows.GetString(9), rows.GetInt64(10)));
        return result;
    }

    private bool Sum(Guid owner, string kind, long seconds, long now)
    {
        if (!ValidKind(kind) || seconds is < 30 or > 86400) return false;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO statistics(owner,day,kind,seconds,plays)
            SELECT $u,$d,$k,$s,1 WHERE EXISTS (SELECT 1 FROM statistics_consent WHERE owner=$u)
            ON CONFLICT(owner,day,kind) DO UPDATE SET seconds=seconds+$s, plays=plays+1
            """;
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$d", Day(now));
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$s", seconds);
        return cmd.ExecuteNonQuery() == 1;
    }

    internal List<StatisticsDay> Statistics(Guid owner, int limit, long now)
    {
        var consent = Consent(owner, limit);
        var result = new List<StatisticsDay>();
        if (!consent.Granted) return result;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT day,kind,seconds,plays FROM statistics WHERE owner=$u AND day>$d ORDER BY day,kind";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$d", Day(now) - consent.RetentionDays);
        using var rows = cmd.ExecuteReader();
        while (rows.Read()) result.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetInt64(2), rows.GetInt64(3)));
        return result;
    }

    /// Removes sums older than the account's retention (never longer than the server's limit). With statistics switched off on
    /// the server nothing is recorded, but what exists still ages out.
    internal int PruneStatistics(int limit, long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            DELETE FROM statistics WHERE day <= $today - MIN($limit, COALESCE(
                (SELECT retention FROM statistics_consent c WHERE c.owner=statistics.owner), 0))
            """;
        cmd.Parameters.AddWithValue("$today", Day(now));
        cmd.Parameters.AddWithValue("$limit", Retention(limit));
        var removed = cmd.ExecuteNonQuery();
        // Single playbacks age out after the account's shorter time for them; without the second consent none may exist.
        cmd.CommandText = """
            DELETE FROM statistics_plays WHERE at <= $now - 86400 * MIN($limit, COALESCE(
                (SELECT MIN(c.retention, c.history) FROM statistics_consent c
                 WHERE c.owner=statistics_plays.owner AND c.detail=1), 0))
            """;
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
        return removed;
    }
}

/// Measures how long something actually played. Jellyfin reports progress every few seconds; the time between two reports counts
/// unless the earlier one said "paused". A gap longer than `Gap` (app in the background, connection lost) counts as `Gap` only.
internal sealed class PlayClock
{
    internal const long Gap = 30;
    private readonly record struct Running(long At, long Seconds, bool Paused, string Method);
    private readonly ConcurrentDictionary<string, Running> sessions = new();

    internal void Report(string key, bool paused, long now, string method = "unknown") => sessions.AddOrUpdate(key,
        _ => new(now, 0, paused, method),
        (_, last) => new(now, last.Seconds + (last.Paused ? 0 : Math.Clamp(now - last.At, 0, Gap)), paused,
            DeviceStore.Worse(last.Method, method)));

    internal long Stop(string key, long now) => Stop(key, now, out _);

    internal long Stop(string key, long now, out string method)
    {
        method = "unknown";
        if (!sessions.TryRemove(key, out var last)) return 0;
        method = last.Method;
        return last.Seconds + (last.Paused ? 0 : Math.Clamp(now - last.At, 0, Gap));
    }

    /// Sessions that never reported a stop (app killed) must not pile up.
    internal void Forget(long before)
    {
        foreach (var entry in sessions)
            if (entry.Value.At < before) sessions.TryRemove(entry.Key, out _);
    }
}
