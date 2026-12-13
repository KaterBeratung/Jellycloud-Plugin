// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Jellycloud.Host;

public sealed record DeviceChallenge(Guid BindingId, string Message, long ExpiresAt, Guid InstallationId, string PluginPublicKey);
public sealed record DeviceSummary(Guid BindingId, Guid UserId, long RegisteredAt, long PushUntil = 0);

internal sealed partial class DeviceStore(string folder, Installation installation)
{
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(folder, "installation.db"), Mode = SqliteOpenMode.ReadWrite, ForeignKeys = true,
            DefaultTimeout = 1, Pooling = false
        }.ToString());
        db.Open();
        return db;
    }

    private static byte[] SessionHash(string session) => SHA256.HashData(Encoding.UTF8.GetBytes(session));

    internal static bool ValidKey(byte[] spki)
    {
        if (spki.Length != 91) return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out var length);
            return length == spki.Length &&
                key.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value &&
                key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(spki);
        }
        catch (CryptographicException) { return false; }
    }

    internal DeviceChallenge? Begin(Guid user, string session, byte[] publicKey, long now)
    {
        if (!ValidKey(publicKey)) return null;
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM devices WHERE expires <= $now";
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();

        var binding = Guid.NewGuid();
        var expires = now + 300;
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var digest = Convert.ToHexStringLower(SHA256.HashData(publicKey));
        var message = Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"Jellycloud.Device.v1\n{installation.Id:D}\n{installation.Fingerprint}\n{user:N}\n{binding:D}\n{digest}\n{expires}\n{nonce}"));
        cmd.CommandText = """
            INSERT INTO devices(binding, owner, publicKey, sessionHash, message, expires)
            SELECT $binding, $owner, $key, $session, $message, $expires
            WHERE (SELECT COUNT(*) FROM devices WHERE owner=$owner) < 32
              AND (SELECT COUNT(*) FROM devices WHERE owner=$owner AND expires IS NOT NULL) < 4
            ON CONFLICT(publicKey) DO NOTHING
            """;
        cmd.Parameters.AddWithValue("$binding", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$owner", user.ToString("N"));
        cmd.Parameters.AddWithValue("$key", publicKey);
        cmd.Parameters.AddWithValue("$session", SessionHash(session));
        cmd.Parameters.AddWithValue("$message", message);
        cmd.Parameters.AddWithValue("$expires", expires);
        var added = cmd.ExecuteNonQuery();
        tx.Commit();
        return added == 1 ? new(binding, Convert.ToBase64String(message), expires, installation.Id, installation.PublicKey) : null;
    }

    internal bool Finish(Guid user, string session, Guid binding, byte[] signature, long now)
    {
        if (signature.Length != 64) return false;
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        const string pending = "binding=$binding AND owner=$owner AND sessionHash=$session AND expires>$now";
        cmd.CommandText = "SELECT publicKey,message FROM devices WHERE " + pending;
        cmd.Parameters.AddWithValue("$binding", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$owner", user.ToString("N"));
        cmd.Parameters.AddWithValue("$session", SessionHash(session));
        cmd.Parameters.AddWithValue("$now", now);
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read()) return false;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo((byte[])row[0], out _);
            if (!key.VerifyData((byte[])row[1], signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return false;
        }
        cmd.CommandText = "UPDATE devices SET registered=$now,sessionHash=NULL,message=NULL,expires=NULL WHERE " + pending;
        var changed = cmd.ExecuteNonQuery();
        tx.Commit();
        return changed == 1;
    }

    internal List<DeviceSummary> List(Guid? owner)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT binding,owner,registered,CASE WHEN grant IS NOT NULL AND validUntil>unixepoch() THEN validUntil ELSE 0 END
            FROM devices
            WHERE registered IS NOT NULL AND ($owner IS NULL OR owner=$owner)
            ORDER BY registered DESC, binding
            """;
        cmd.Parameters.AddWithValue("$owner", (object?)owner?.ToString("N") ?? DBNull.Value);
        using var rows = cmd.ExecuteReader();
        var result = new List<DeviceSummary>();
        while (rows.Read()) result.Add(new(rows.GetGuid(0), Guid.Parse(rows.GetString(1)), rows.GetInt64(2), rows.GetInt64(3)));
        return result;
    }

    internal void Remove(Guid? owner, Guid binding)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM devices WHERE binding=$binding AND ($owner IS NULL OR owner=$owner)";
        cmd.Parameters.AddWithValue("$binding", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$owner", (object?)owner?.ToString("N") ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    internal static byte[] RevocationMessage(Guid installationId, Guid binding) => Encoding.ASCII.GetBytes(
        FormattableString.Invariant($"Jellycloud.Revoke.v1\n{installationId:D}\n{binding:D}"));

    /// Delete-only and idempotent: the device signs this once before it forgets its key, so no Jellyfin session is needed later.
    internal bool Revoke(Guid binding, byte[] signature)
    {
        if (signature.Length != 64) return false;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT publicKey FROM devices WHERE binding=$binding AND registered IS NOT NULL";
        cmd.Parameters.AddWithValue("$binding", binding.ToString("D"));
        if (cmd.ExecuteScalar() is not byte[] spki) return false;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        if (!key.VerifyData(RevocationMessage(installation.Id, binding), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return false;
        cmd.CommandText = "DELETE FROM devices WHERE binding=$binding";
        return cmd.ExecuteNonQuery() == 1;
    }

    /// Owners that still hold a binding, stored settings or a statistics consent; the host removes those whose Jellyfin account is gone.
    internal List<Guid> Owners()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT owner FROM devices UNION SELECT owner FROM settings UNION SELECT owner FROM statistics_consent";
        using var rows = cmd.ExecuteReader();
        var result = new List<Guid>();
        while (rows.Read()) result.Add(Guid.Parse(rows.GetString(0)));
        return result;
    }

    internal void Forget(Guid owner)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM devices WHERE owner=$owner; DELETE FROM settings WHERE owner=$owner; " +
            "DELETE FROM statistics_consent WHERE owner=$owner; DELETE FROM statistics WHERE owner=$owner; " +
            "DELETE FROM statistics_plays WHERE owner=$owner; " +
            "DELETE FROM requests WHERE owner=$owner";
        cmd.Parameters.AddWithValue("$owner", owner.ToString("N"));
        cmd.ExecuteNonQuery();
    }
}
