// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed record Delivery(Guid Binding, Guid Owner, string Id, string Kind, Guid? ItemId,
    string? MediaType, int? TmdbId, long Expires, int Attempts, string? Status);

internal sealed partial class DeviceStore
{
    private IDataProtector Protector(string purpose) =>
        DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(folder, "keys"))).CreateProtector(purpose);

    internal bool Enable(Guid owner, Guid binding, string grant, long expires, byte[] signature)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (expires <= now || expires > now + 2592090 || signature.Length != 64 ||
            grant.Length is < 128 or > 2048 || grant.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')) return false;
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT publicKey FROM devices WHERE binding=$b AND owner=$u AND registered IS NOT NULL";
        cmd.Parameters.AddWithValue("$b", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        if (cmd.ExecuteScalar() is not byte[] spki) return false;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        var data = FormattableString.Invariant($"Jellycloud.Grant.v1\n{binding:D}\n{grant}\n{expires}");
        if (!key.VerifyData(Encoding.ASCII.GetBytes(data), signature, HashAlgorithmName.SHA256)) return false;
        cmd.CommandText = """
            UPDATE devices SET grant=$g, validUntil=$e WHERE binding=$b AND owner=$u
                AND (validUntil IS NULL OR validUntil<$e)
            """;
        cmd.Parameters.AddWithValue("$g", Protector("Jellycloud.Grant." + binding).Protect(Encoding.ASCII.GetBytes(grant)));
        cmd.Parameters.AddWithValue("$e", expires);
        var changed = cmd.ExecuteNonQuery();
        tx.Commit();
        return changed == 1;
    }

    /// Bits of the per-device rules. The first five match the personal Seerr mask of the app and the relay. 256 is "first
    /// episodes of a requested series" (0.6); unlike the others it is only sent to a
    /// device that asked for it: an app that does not know the bit tells first episodes itself, and must not get them twice.
    internal static int Flag(string kind) => kind switch {
        "available" => 1, "approved" => 2, "declined" => 4, "failed" => 8, "pending" => 16,
        "movie" => 32, "series" => 64, "episode" => 128, "partial" => 256, _ => 0 };

    internal bool Rules(Guid owner, Guid binding, int mask)
    {
        if (mask is < 0 or > 511) return false;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE devices SET rules=$m WHERE binding=$b AND owner=$u AND registered IS NOT NULL;
            """;
        cmd.Parameters.AddWithValue("$b", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$m", mask);
        return cmd.ExecuteNonQuery() == 1;
    }

    /// The relay answered 410: this grant can never deliver again. The device renews it the next time the app is active.
    internal void Expire(Guid binding)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            UPDATE devices SET grant=NULL WHERE binding=$b;
            DELETE FROM deliveries WHERE binding=$b AND status='queued';
            """;
        cmd.Parameters.AddWithValue("$b", binding.ToString("D"));
        cmd.ExecuteNonQuery();
    }

    internal sealed record Health(int Devices, int Active, int Queued, long OldestDue, Dictionary<string,int> Recent);

    internal Health Summary()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT (SELECT COUNT(*) FROM devices WHERE registered IS NOT NULL),
                   (SELECT COUNT(*) FROM devices WHERE grant IS NOT NULL AND validUntil>unixepoch()),
                   (SELECT COUNT(*) FROM deliveries WHERE status='queued' AND expires>unixepoch()),
                   (SELECT COALESCE(MIN(due),0) FROM deliveries WHERE status='queued' AND expires>unixepoch())
            """;
        int devices, active, queued; long oldest;
        using (var row = cmd.ExecuteReader())
        {
            row.Read();
            (devices, active, queued, oldest) = (row.GetInt32(0), row.GetInt32(1), row.GetInt32(2), row.GetInt64(3));
        }
        cmd.CommandText = "SELECT status,COUNT(*) FROM deliveries WHERE expires>unixepoch()-64800 GROUP BY status";
        var recent = new Dictionary<string,int>();
        using (var rows = cmd.ExecuteReader()) while (rows.Read()) recent[rows.GetString(0)] = rows.GetInt32(1);
        return new(devices, active, queued, oldest, recent);
    }

    internal void Disable(Guid user, Guid binding)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM deliveries WHERE binding=$b AND EXISTS (SELECT 1 FROM devices WHERE binding=$b AND owner=$u);
            UPDATE devices SET grant=NULL WHERE binding=$b AND owner=$u;
            """;
        cmd.Parameters.AddWithValue("$b", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$u", user.ToString("N"));
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    internal int Enqueue(Guid? owner, Guid? binding, string kind, string source, Guid? item = null,
        string? media = null, int? tmdb = null, int delay = 0)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO deliveries(id,binding,kind,item,media,tmdb,source,due,expires)
            SELECT lower(hex(randomblob(16))),binding,$kind,$item,$media,$tmdb,$source,unixepoch()+$delay,unixepoch()+21600
            FROM devices WHERE grant IS NOT NULL AND validUntil>unixepoch()
              AND ($owner IS NULL OR owner=$owner) AND ($binding IS NULL OR binding=$binding)
              AND (SELECT COUNT(*) FROM deliveries WHERE status='queued' AND binding=devices.binding)<200
              AND CASE WHEN $flag=256 THEN (COALESCE(rules,0) & 256)<>0
                       ELSE rules IS NULL OR $flag=0 OR (rules & $flag)<>0 END
              AND ($item IS NULL OR (
                (SELECT COUNT(*) FROM deliveries WHERE binding=devices.binding AND item IS NOT NULL
                    AND expires>unixepoch()+21000)<5
                AND (SELECT COUNT(*) FROM deliveries WHERE binding=devices.binding AND item IS NOT NULL
                    AND expires>unixepoch())<20))
            """;
        cmd.Parameters.AddWithValue("$flag", Flag(kind));
        cmd.Parameters.AddWithValue("$owner", (object?)owner?.ToString("N") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$binding", (object?)binding?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$item", (object?)item?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$media", (object?)media ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tmdb", (object?)tmdb ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$delay", delay);
        return cmd.ExecuteNonQuery();
    }

    internal List<Delivery> Jobs(Guid? user = null, Guid? binding = null, Guid? id = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT d.binding,d.owner,j.id,j.kind,j.item,j.media,j.tmdb,j.expires,j.attempts,j.status
            FROM deliveries j JOIN devices d ON j.binding=d.binding
            WHERE d.grant IS NOT NULL AND d.validUntil>unixepoch() AND
              (($id IS NULL AND j.status='queued' AND j.due<=unixepoch() AND j.expires>unixepoch())
              OR (j.id=$id AND d.binding=$b AND d.owner=$u AND j.status IN ('accepted','queued')))
            ORDER BY j.due LIMIT 10
            """;
        cmd.Parameters.AddWithValue("$id", (object?)id?.ToString("N") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$b", (object?)binding?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$u", (object?)user?.ToString("N") ?? DBNull.Value);
        using var row = cmd.ExecuteReader();
        var result = new List<Delivery>();
        while (row.Read()) result.Add(new(row.GetGuid(0),Guid.Parse(row.GetString(1)),row.GetString(2),row.GetString(3),
            row.IsDBNull(4) ? null : row.GetGuid(4), row.IsDBNull(5) ? null : row.GetString(5),
            row.IsDBNull(6) ? null : row.GetInt32(6),row.GetInt64(7),row.GetInt32(8),row.GetString(9)));
        return result;
    }

    internal string? Signed(Delivery job)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT protectedKey,grant FROM installation,devices WHERE binding=$b AND owner=$u AND validUntil>unixepoch()
              AND grant IS NOT NULL AND EXISTS (SELECT 1 FROM deliveries WHERE id=$id AND status='queued')
            """;
        var binding = job.Binding.ToString("D");
        cmd.Parameters.AddWithValue("$b", binding);
        cmd.Parameters.AddWithValue("$u", job.Owner.ToString("N"));
        cmd.Parameters.AddWithValue("$id", job.Id);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return null;
        var grant = Encoding.ASCII.GetString(Protector("Jellycloud.Grant." + binding).Unprotect((byte[])row[1]));
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var data = FormattableString.Invariant($"Jellycloud.Send.v1\nPOST\n/v1/send\n{binding}\n{grant}\n{job.Id}\n{job.Kind}\n{timestamp}\n{job.Expires}");
        using var key = ECDsa.Create();
        var raw = Protector("Jellycloud.Installation.v1").Unprotect((byte[])row[0]);
        try { key.ImportPkcs8PrivateKey(raw, out _); }
        finally { CryptographicOperations.ZeroMemory(raw); }
        if (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) != installation.PublicKey) return null;
        var signature = Convert.ToBase64String(key.SignData(Encoding.ASCII.GetBytes(data),HashAlgorithmName.SHA256));
        return JsonSerializer.Serialize(new { binding, grant, id=job.Id, kind=job.Kind, timestamp, expires=job.Expires, signature });
    }

    internal void Complete(Delivery job, string status, int retry = 0)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE deliveries SET status=$s,attempts=attempts+1,due=unixepoch()+$r WHERE id=$id";
        cmd.Parameters.AddWithValue("$id",job.Id);
        cmd.Parameters.AddWithValue("$s",status);
        cmd.Parameters.AddWithValue("$r",retry);
        cmd.ExecuteNonQuery();
    }

    internal void Prune()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            DELETE FROM deliveries WHERE expires<unixepoch()-604800 OR (expires<=unixepoch() AND status='queued');
            DELETE FROM devices WHERE expires<=unixepoch();
            UPDATE devices SET grant=NULL WHERE grant IS NOT NULL AND validUntil<=unixepoch()
            """;
        cmd.ExecuteNonQuery();
    }
}
