// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed record StoredSettings(long Revision, long Updated, string Body);

/// Per-user settings with optimistic concurrency: a write names the revision it was based on, a repeated write is recognised by
/// its operation id. The body is an opaque JSON object; merging happens on the device, which sees the conflicting state.
internal sealed partial class DeviceStore
{
    internal const int SettingsLimit = 32768;
    internal enum SettingsWrite { Stored, Conflict, Invalid }

    internal static bool ValidSettings(int schema, string body)
    {
        if (schema != 1 || body.Length is 0 or > SettingsLimit) return false;
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 });
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    internal StoredSettings? Settings(Guid owner, int schema)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT revision,updated,body FROM settings WHERE owner=$u AND schema=$s";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$s", schema);
        using var row = cmd.ExecuteReader();
        return row.Read() ? new(row.GetInt64(0), row.GetInt64(1), row.GetString(2)) : null;
    }

    /// `based` is the revision the device last saw, 0 for "nothing stored yet".
    internal (SettingsWrite Result, StoredSettings? Current) Store(Guid owner, int schema, long based, Guid operation,
        string body, long now)
    {
        if (based < 0 || operation == Guid.Empty || !ValidSettings(schema, body)) return (SettingsWrite.Invalid, null);
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT revision,updated,body,operation FROM settings WHERE owner=$u AND schema=$s";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$s", schema);
        StoredSettings? current = null;
        string? last = null;
        using (var row = cmd.ExecuteReader())
            if (row.Read()) (current, last) = (new(row.GetInt64(0), row.GetInt64(1), row.GetString(2)), row.GetString(3));
        // The answer to the first attempt was lost: the same operation must not count as a conflict with itself.
        if (current != null && last == operation.ToString("N") && current.Body == body) return (SettingsWrite.Stored, current);
        if ((current?.Revision ?? 0) != based) return (SettingsWrite.Conflict, current);
        var next = new StoredSettings(based + 1, now, body);
        cmd.CommandText = """
            INSERT INTO settings(owner,schema,revision,body,updated,operation) VALUES($u,$s,$r,$b,$t,$o)
            ON CONFLICT(owner,schema) DO UPDATE SET revision=$r,body=$b,updated=$t,operation=$o
            """;
        cmd.Parameters.AddWithValue("$r", next.Revision);
        cmd.Parameters.AddWithValue("$b", body);
        cmd.Parameters.AddWithValue("$t", now);
        cmd.Parameters.AddWithValue("$o", operation.ToString("N"));
        cmd.ExecuteNonQuery();
        tx.Commit();
        return (SettingsWrite.Stored, next);
    }

    internal void ClearSettings(Guid owner, int schema)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM settings WHERE owner=$u AND schema=$s";
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$s", schema);
        cmd.ExecuteNonQuery();
    }
}
