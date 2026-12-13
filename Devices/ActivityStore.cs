// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.Jellycloud.Host;

/// One update the relay should pass on. `Token` and `Proof` are what the device handed over for exactly this activity.
internal sealed record ActivityJob(string Id, Guid Binding, Guid Owner, string Token, string Proof, long ValidUntil,
    string Event, string State, int Percent);

/// Server-side Live Activities (0.6). The app starts the activity on the device and hands over its own ActivityKit push token,
/// signed with the device key and valid for at most eight hours. That token is separate from the push registration of the
/// device: it can only update this one activity and dies with it. The plugin sends states and a percentage, never a title.
internal sealed partial class DeviceStore
{
    internal const int ActivityLifetime = 28800;      // eight hours: the longest ActivityKit keeps an activity running
    internal const int ActivityUpdates = 60;          // per activity over its whole life
    internal const int ActivityInterval = 300;        // seconds between two percentages
    internal const int ActivityStateInterval = 60;    // seconds between two states

    internal static bool ActivityToken(string? token) =>
        token is { Length: >= 64 and <= 400 } && token.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    internal static string ActivityProof(Guid binding, string token, long expires) =>
        FormattableString.Invariant($"Jellycloud.Activity.v1\n{binding:D}\n{token}\n{expires}");

    /// Null: not allowed. Only the account that requested the title, only a paired device with a valid push grant, at most
    /// five activities per device. A second start for the same title replaces the first.
    internal string? StartActivity(Guid owner, Guid binding, string media, int tmdb, string? token, long expires,
        byte[]? signature, long now)
    {
        if (media is not ("movie" or "tv") || tmdb <= 0 || !ActivityToken(token) || signature is not { Length: 64 } ||
            expires <= now + 60 || expires > now + ActivityLifetime + 90 || !Requested(owner, media, tmdb, now)) return null;
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT publicKey FROM devices WHERE binding=$b AND owner=$u AND registered IS NOT NULL
              AND grant IS NOT NULL AND validUntil>$now
            """;
        var id = binding.ToString("D");
        cmd.Parameters.AddWithValue("$b", id);
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.Parameters.AddWithValue("$now", now);
        if (cmd.ExecuteScalar() is not byte[] spki) return null;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        if (!key.VerifyData(Encoding.ASCII.GetBytes(ActivityProof(binding, token!, expires)), signature, HashAlgorithmName.SHA256))
            return null;
        cmd.CommandText = """
            DELETE FROM activities WHERE validUntil<=$now OR (binding=$b AND media=$m AND tmdb=$t);
            INSERT INTO activities(id,binding,media,tmdb,token,grant,validUntil,started)
            SELECT $id,$b,$m,$t,$token,$proof,$e,$now WHERE (SELECT COUNT(*) FROM activities WHERE binding=$b)<5
            """;
        var activity = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var protector = Protector("Jellycloud.Activity." + id);
        cmd.Parameters.AddWithValue("$id", activity);
        cmd.Parameters.AddWithValue("$m", media);
        cmd.Parameters.AddWithValue("$t", tmdb);
        cmd.Parameters.AddWithValue("$token", protector.Protect(Encoding.ASCII.GetBytes(token!)));
        cmd.Parameters.AddWithValue("$proof", protector.Protect(signature));
        cmd.Parameters.AddWithValue("$e", expires);
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT 1 FROM activities WHERE id=$id";
        var stored = cmd.ExecuteScalar() != null;
        tx.Commit();
        return stored ? activity : null;
    }

    internal void EndActivity(Guid owner, Guid binding, string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            DELETE FROM activities WHERE id=$id AND binding=$b
              AND EXISTS (SELECT 1 FROM devices WHERE binding=$b AND owner=$u)
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$b", binding.ToString("D"));
        cmd.Parameters.AddWithValue("$u", owner.ToString("N"));
        cmd.ExecuteNonQuery();
    }

    /// What to do with an activity now. Null: nothing. "end" once the title is imported, the updates are used up or the token
    /// is about to expire. Never more than one message a minute, whatever happens (a failed try counts).
    internal static (string Event, string State, int Percent)? ActivityStep(ArrProgress? progress, string? sentState,
        int sentPercent, long lastSent, int sent, long validUntil, long now)
    {
        if (lastSent > 0 && now - lastSent < ActivityStateInterval) return null;
        if (validUntil - now <= 120) return ("end", sentState ?? "queued", sentPercent);
        if (progress == null) return null;
        if (progress.State == "imported") return ("end", "imported", 100);
        if (sent >= ActivityUpdates - 1) return ("end", progress.State, progress.Percent);
        if (progress.State != sentState) return ("update", progress.State, progress.Percent);
        return progress.Percent != sentPercent && now - lastSent >= ActivityInterval ? ("update", progress.State, progress.Percent) : null;
    }

    internal List<ActivityJob> ActivityJobs(long now)
    {
        var result = new List<ActivityJob>();
        var rows = new List<(string Id, Guid Binding, Guid Owner, string Media, int Tmdb, byte[] Token, byte[] Proof, long Until,
            string? State, int Percent, long LastSent, int Sent)>();
        using (var db = Open())
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                DELETE FROM activities WHERE validUntil<=$now;
                SELECT a.id,a.binding,d.owner,a.media,a.tmdb,a.token,a.grant,a.validUntil,a.state,COALESCE(a.percent,0),a.lastSent,a.sent
                FROM activities a JOIN devices d ON a.binding=d.binding
                WHERE d.grant IS NOT NULL AND d.validUntil>$now ORDER BY a.lastSent LIMIT 20
                """;
            cmd.Parameters.AddWithValue("$now", now);
            using var row = cmd.ExecuteReader();
            while (row.Read()) rows.Add((row.GetString(0), row.GetGuid(1), Guid.Parse(row.GetString(2)), row.GetString(3),
                row.GetInt32(4), (byte[])row[5], (byte[])row[6], row.GetInt64(7), row.IsDBNull(8) ? null : row.GetString(8),
                row.GetInt32(9), row.GetInt64(10), row.GetInt32(11)));
        }
        foreach (var row in rows)
        {
            // The title must still be a request of the account: a withdrawn or expired request ends the activity.
            (string Event, string State, int Percent)? next = Requested(row.Owner, row.Media, row.Tmdb, now)
                ? ActivityStep(Progress(row.Media, row.Tmdb, now), row.State, row.Percent, row.LastSent, row.Sent, row.Until, now)
                : row.LastSent > 0 && now - row.LastSent < ActivityStateInterval ? null : ("end", row.State ?? "queued", row.Percent);
            if (next is not { } step) continue;
            var protector = Protector("Jellycloud.Activity." + row.Binding.ToString("D"));
            result.Add(new(row.Id, row.Binding, row.Owner, Encoding.ASCII.GetString(protector.Unprotect(row.Token)),
                Convert.ToBase64String(protector.Unprotect(row.Proof)), row.Until, step.Event, step.State, step.Percent));
        }
        return result;
    }

    /// The request for the relay, signed with the installation key like a delivery. Null: grant or activity gone meanwhile.
    internal string? SignedActivity(ActivityJob job, long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT protectedKey,grant FROM installation,devices WHERE binding=$b AND owner=$u AND validUntil>unixepoch()
              AND grant IS NOT NULL AND EXISTS (SELECT 1 FROM activities WHERE id=$id)
            """;
        var binding = job.Binding.ToString("D");
        cmd.Parameters.AddWithValue("$b", binding);
        cmd.Parameters.AddWithValue("$u", job.Owner.ToString("N"));
        cmd.Parameters.AddWithValue("$id", job.Id);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return null;
        var grant = Encoding.ASCII.GetString(Protector("Jellycloud.Grant." + binding).Unprotect((byte[])row[1]));
        var data = FormattableString.Invariant(
            $"Jellycloud.Activity.Send.v1\nPOST\n/v1/activity\n{binding}\n{grant}\n{job.Token}\n{job.ValidUntil}\n{job.Event}\n{job.State}\n{job.Percent}\n{now}");
        using var key = ECDsa.Create();
        var raw = Protector("Jellycloud.Installation.v1").Unprotect((byte[])row[0]);
        try { key.ImportPkcs8PrivateKey(raw, out _); }
        finally { CryptographicOperations.ZeroMemory(raw); }
        if (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) != installation.PublicKey) return null;
        var signature = Convert.ToBase64String(key.SignData(Encoding.ASCII.GetBytes(data), HashAlgorithmName.SHA256));
        // Numbers as text: the relay reads every field as a string, like /v1/send.
        return JsonSerializer.Serialize(new {
            binding, grant, token = job.Token, proof = job.Proof, expires = Invariant(job.ValidUntil), @event = job.Event,
            state = job.State, percent = Invariant(job.Percent), timestamp = Invariant(now), signature
        });
    }

    /// `delivered` false: the relay did not take it; only the time is noted so the next try waits its turn.
    internal void ActivitySent(ActivityJob job, bool delivered, bool gone, long now)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = gone || (delivered && job.Event == "end")
            ? "DELETE FROM activities WHERE id=$id"
            : delivered
                ? "UPDATE activities SET state=$s, percent=$p, lastSent=$now, sent=sent+1 WHERE id=$id"
                : "UPDATE activities SET lastSent=$now WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", job.Id);
        cmd.Parameters.AddWithValue("$s", job.State);
        cmd.Parameters.AddWithValue("$p", job.Percent);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
    }

    internal int ActivityCount()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM activities WHERE validUntil>unixepoch()";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
