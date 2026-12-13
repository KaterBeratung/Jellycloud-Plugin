// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed record ArrConnection(string Service, string Address, string? Version, long Checked, int Failures);
internal sealed record ArrQueueItem(string Service, string Download, string Media, int Tmdb, string Title, string State, int Percent);
internal sealed record ArrProgress(string State, int Percent, long Updated);

/// Optional connection to Radarr and Sonarr (0.6): an administrator stores address and API key, the plugin then reads the
/// download queue. It only ever reads (`GET /api/v3/queue`, `GET /api/v3/system/status`); nothing is changed in Radarr or
/// Sonarr. The key is kept encrypted (Data Protection, own purpose per service) and never leaves the server again: no endpoint
/// returns it, not even to administrators.
internal sealed partial class DeviceStore
{
    internal const int ArrQueueLimit = 200;

    /// An address an administrator may store. HTTPS anywhere; plain HTTP only where the key stays on the host or the local
    /// network (loopback, private address, host name without a dot such as a container name). No user info, query or fragment.
    internal static Uri? ArrAddress(string? text)
    {
        if (text is not { Length: > 0 and <= 200 } || !Uri.TryCreate(text.TrimEnd('/'), UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.Host.Length == 0) return null;
        if (uri.Scheme == Uri.UriSchemeHttps) return uri;
        if (uri.Scheme != Uri.UriSchemeHttp) return null;
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
        {
            if (IPAddress.IsLoopback(ip)) return uri;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6UniqueLocal || ip.IsIPv6LinkLocal ? uri : null;
            var b = ip.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ? uri : null;
        }
        return uri.Host == "localhost" || !uri.Host.Contains('.') ? uri : null;
    }

    internal static bool ArrKey(string? key) => key is { Length: >= 20 and <= 64 } && key.All(char.IsAsciiLetterOrDigit);

    internal bool SetArrConnection(string service, string? address, string? key)
    {
        if (service is not ("radarr" or "sonarr") || ArrAddress(address) is not { } uri || !ArrKey(key)) return false;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO arr_connections(service,address,protectedKey) VALUES($s,$a,$k)
            ON CONFLICT(service) DO UPDATE SET address=$a, protectedKey=$k, version=NULL, checked=NULL, failures=0;
            DELETE FROM arr_queue WHERE service=$s
            """;
        cmd.Parameters.AddWithValue("$s", service);
        cmd.Parameters.AddWithValue("$a", uri.AbsoluteUri.TrimEnd('/'));
        cmd.Parameters.AddWithValue("$k", Protector("Jellycloud.Arr." + service).Protect(Encoding.ASCII.GetBytes(key!)));
        cmd.ExecuteNonQuery();
        return true;
    }

    internal void RemoveArrConnection(string service)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM arr_connections WHERE service=$s; DELETE FROM arr_queue WHERE service=$s";
        cmd.Parameters.AddWithValue("$s", service);
        cmd.ExecuteNonQuery();
    }

    internal List<ArrConnection> ArrConnections()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT service,address,version,COALESCE(checked,0),failures FROM arr_connections ORDER BY service";
        using var rows = cmd.ExecuteReader();
        var result = new List<ArrConnection>();
        while (rows.Read()) result.Add(new(rows.GetString(0), rows.GetString(1), rows.IsDBNull(2) ? null : rows.GetString(2),
            rows.GetInt64(3), rows.GetInt32(4)));
        return result;
    }

    /// Address and key for one request. The caller must not log or keep the key.
    internal (Uri Address, string Key)? ArrSecret(string service)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT address,protectedKey FROM arr_connections WHERE service=$s";
        cmd.Parameters.AddWithValue("$s", service);
        using var row = cmd.ExecuteReader();
        if (!row.Read() || ArrAddress(row.GetString(0)) is not { } uri) return null;
        return (uri, Encoding.ASCII.GetString(Protector("Jellycloud.Arr." + service).Unprotect((byte[])row[1])));
    }

    internal void ArrChecked(string service, bool reached, string? version, long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = reached
            ? "UPDATE arr_connections SET checked=$now, failures=0, version=COALESCE($v,version) WHERE service=$s"
            : "UPDATE arr_connections SET checked=$now, failures=MIN(failures+1,12) WHERE service=$s";
        cmd.Parameters.AddWithValue("$s", service);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$v", (object?)version ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// Reads one page of `GET /api/v3/queue` (with `includeMovie` or `includeSeries`). Entries without a TMDB id or a download
    /// id are skipped; an unknown state counts as "queued". Null: not a queue page at all.
    internal static List<ArrQueueItem>? ParseQueue(string service, JsonElement page)
    {
        if (service is not ("radarr" or "sonarr") || page.ValueKind != JsonValueKind.Object ||
            !page.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array) return null;
        static string? Text(JsonElement parent, string key) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        static double Number(JsonElement parent, string key) =>
            parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) ? n : 0;
        var result = new List<ArrQueueItem>();
        foreach (var record in records.EnumerateArray())
        {
            if (result.Count >= ArrQueueLimit) break;
            if (record.ValueKind != JsonValueKind.Object ||
                !record.TryGetProperty(service == "radarr" ? "movie" : "series", out var title) ||
                title.ValueKind != JsonValueKind.Object || !title.TryGetProperty("tmdbId", out var id) ||
                id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out var tmdb) || tmdb <= 0) continue;
            var download = Text(record, "downloadId");
            if (download is not { Length: > 0 and <= 128 })
            {
                if (!record.TryGetProperty("id", out var row) || row.ValueKind != JsonValueKind.Number) continue;
                download = "row:" + row.GetRawText();
                if (download.Length > 32) continue;
            }
            var tracked = Text(record, "trackedDownloadState");
            var status = Text(record, "status");
            var state = Text(record, "trackedDownloadStatus") is "warning" or "error" && tracked is "importPending" or "importBlocked" or "failedPending" or "failed"
                ? "attention"
                : tracked switch {
                    "importing" or "imported" or "importPending" => "importing",
                    "importBlocked" or "failedPending" or "failed" => "attention",
                    "downloading" => status is "queued" or "delay" ? "queued" : "downloading",
                    _ => status is "downloading" or "paused" or "completed" ? "downloading" : "queued"
                };
            var size = Number(record, "size");
            var left = Number(record, "sizeleft");
            var percent = size > 0 ? (int)Math.Clamp(Math.Floor((size - left) * 100 / size), 0, 100) : 0;
            var name = Text(title, "title") ?? "";
            result.Add(new(service, download, service == "radarr" ? "movie" : "tv", tmdb, name.Length > 200 ? name[..200] : name,
                state, state == "importing" ? 100 : percent));
        }
        return result;
    }

    /// The queue of a service as it is now: what left the queue is gone here too.
    internal void ReplaceQueue(string service, IReadOnlyCollection<ArrQueueItem> items, long now)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM arr_queue WHERE service=$s";
        cmd.Parameters.AddWithValue("$s", service);
        cmd.ExecuteNonQuery();
        cmd.CommandText = """
            INSERT OR REPLACE INTO arr_queue(service,download,media,tmdb,title,state,percent,updated)
            VALUES($s,$d,$m,$t,$title,$state,$p,$now)
            """;
        var names = new[] { "$d", "$m", "$t", "$title", "$state", "$p", "$now" };
        foreach (var name in names) cmd.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter { ParameterName = name });
        foreach (var item in items.Where(item => item.Service == service).Take(ArrQueueLimit))
        {
            cmd.Parameters["$d"].Value = item.Download;
            cmd.Parameters["$m"].Value = item.Media;
            cmd.Parameters["$t"].Value = item.Tmdb;
            cmd.Parameters["$title"].Value = item.Title;
            cmd.Parameters["$state"].Value = item.State;
            cmd.Parameters["$p"].Value = item.Percent;
            cmd.Parameters["$now"].Value = now;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    internal List<ArrQueueItem> ArrQueue()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT service,download,media,tmdb,title,state,percent FROM arr_queue ORDER BY service,title LIMIT 200";
        using var rows = cmd.ExecuteReader();
        var result = new List<ArrQueueItem>();
        while (rows.Read()) result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetInt32(3),
            rows.GetString(4), rows.GetString(5), rows.GetInt32(6)));
        return result;
    }

    internal bool Requested(Guid owner, string media, int tmdb, long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM requests WHERE owner=$u AND media=$m AND tmdb=$t AND at>$now-2592000";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$m", media);
        cmd.Parameters.AddWithValue("$t", tmdb);
        cmd.Parameters.AddWithValue("$now", now);
        return cmd.ExecuteScalar() != null;
    }

    /// One state for a title. Several downloads of a series are summed: the least far state wins ("attention" before all),
    /// the percentage is their average. Without a queue entry the last webhook decides; nothing known: null.
    internal ArrProgress? Progress(string media, int tmdb, long now)
    {
        if (media is not ("movie" or "tv") || tmdb <= 0) return null;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT state,percent,updated FROM arr_queue WHERE media=$m AND tmdb=$t AND updated>$now-900";
        cmd.Parameters.AddWithValue("$m", media);
        cmd.Parameters.AddWithValue("$t", tmdb);
        cmd.Parameters.AddWithValue("$now", now);
        var states = new List<string>();
        long total = 0, updated = 0;
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
            {
                states.Add(rows.GetString(0));
                total += rows.GetInt32(1);
                updated = Math.Max(updated, rows.GetInt64(2));
            }
        if (states.Count > 0)
        {
            var state = states.Contains("attention") ? "attention" : states.Contains("downloading") ? "downloading" :
                states.Contains("queued") ? "queued" : "importing";
            return new(state, (int)(total / states.Count), updated);
        }
        cmd.CommandText = "SELECT state,at FROM arr_events WHERE media=$m AND tmdb=$t ORDER BY at DESC LIMIT 1";
        using var last = cmd.ExecuteReader();
        if (!last.Read()) return null;
        return last.GetString(0) switch {
            "imported" => new("imported", 100, last.GetInt64(1)),
            "attention" => new("attention", 0, last.GetInt64(1)),
            "grabbed" => new("downloading", 0, last.GetInt64(1)),
            _ => null
        };
    }

    internal static string Invariant(long value) => value.ToString(CultureInfo.InvariantCulture);
}
