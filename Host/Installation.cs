// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed record Installation(Guid Id, string Fingerprint, string PublicKey)
{
    internal static Installation Open(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException();
        Directory.CreateDirectory(folder);
        var keys = Directory.CreateDirectory(Path.Combine(folder, "keys"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(keys.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var protector = DataProtectionProvider.Create(keys).CreateProtector("Jellycloud.Installation.v1");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = Path.Combine(folder, "installation.db"), DefaultTimeout = 1, Pooling = false
        }.ToString());
        db.Open();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "PRAGMA user_version";
        var schema = Convert.ToInt32(command.ExecuteScalar());
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (schema == 0)
        {
            command.CommandText = """
                CREATE TABLE installation (singleton INTEGER PRIMARY KEY CHECK(singleton=1),
                    id TEXT NOT NULL, protectedKey BLOB NOT NULL);
                INSERT INTO installation VALUES (1,$id,$key);
                PRAGMA user_version = 1;
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            var raw = key.ExportPkcs8PrivateKey();
            try { command.Parameters.AddWithValue("$key", protector.Protect(raw)); }
            finally { CryptographicOperations.ZeroMemory(raw); }
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        else if (schema is not (1 or 2 or 3 or 4 or 5 or 6)) throw new InvalidDataException();

        if (schema < 2)
        {
            command.CommandText = """
                CREATE TABLE devices (
                    binding TEXT PRIMARY KEY, owner TEXT NOT NULL, publicKey BLOB NOT NULL UNIQUE,
                    sessionHash BLOB, message BLOB, expires INTEGER, registered INTEGER,
                    CHECK ((registered IS NULL AND sessionHash IS NOT NULL AND message IS NOT NULL AND expires IS NOT NULL)
                        OR (registered IS NOT NULL AND sessionHash IS NULL AND message IS NULL AND expires IS NULL))
                );
                CREATE INDEX device_owner ON devices(owner);
                CREATE INDEX device_expiry ON devices(expires);
                PRAGMA user_version = 2;
                """;
            command.ExecuteNonQuery();
        }

        if (schema < 3)
        {
            command.CommandText = """
                ALTER TABLE devices ADD COLUMN grant BLOB;
                ALTER TABLE devices ADD COLUMN validUntil INTEGER;
                CREATE TABLE deliveries (
                  id TEXT PRIMARY KEY, binding TEXT NOT NULL REFERENCES devices(binding) ON DELETE CASCADE,
                  kind TEXT NOT NULL, item TEXT, media TEXT, tmdb INTEGER, source TEXT NOT NULL,
                  due INTEGER NOT NULL, expires INTEGER NOT NULL, attempts INTEGER NOT NULL DEFAULT 0,
                  status TEXT NOT NULL DEFAULT 'queued', UNIQUE(binding,source)
                );
                CREATE INDEX due_jobs ON deliveries(status,due);
                PRAGMA user_version=3;
                """;
            command.ExecuteNonQuery();
        }

        if (schema < 4)
        {
            command.CommandText = """
                ALTER TABLE devices ADD COLUMN rules INTEGER;
                CREATE TABLE settings (
                  owner TEXT NOT NULL, schema INTEGER NOT NULL, revision INTEGER NOT NULL, body BLOB NOT NULL,
                  updated INTEGER NOT NULL, operation TEXT NOT NULL, PRIMARY KEY(owner,schema)
                );
                PRAGMA user_version=4;
                """;
            command.ExecuteNonQuery();
        }

        if (schema < 5)
        {
            command.CommandText = """
                CREATE TABLE statistics_consent (owner TEXT PRIMARY KEY, retention INTEGER NOT NULL);
                CREATE TABLE statistics (
                  owner TEXT NOT NULL, day INTEGER NOT NULL, kind TEXT NOT NULL, seconds INTEGER NOT NULL,
                  plays INTEGER NOT NULL, PRIMARY KEY(owner,day,kind)
                );
                CREATE TABLE requests (
                  owner TEXT NOT NULL, media TEXT NOT NULL, tmdb INTEGER NOT NULL, at INTEGER NOT NULL,
                  PRIMARY KEY(owner,media,tmdb)
                );
                CREATE TABLE arr_events (
                  service TEXT NOT NULL, media TEXT NOT NULL, tmdb INTEGER NOT NULL, state TEXT NOT NULL, at INTEGER NOT NULL,
                  PRIMARY KEY(service,media,tmdb)
                );
                PRAGMA user_version=5;
                """;
            command.ExecuteNonQuery();
        }

        if (schema < 6)
        {
            // 0.6: optional detail of the personal statistics (separate consent), connections to Radarr and Sonarr with their
            // queue, server-side Live Activities, and what "first episodes" needs to know about a Seerr request (its seasons,
            // whether it was told already, whether Seerr closed it). Nothing here is filled unless the matching option is on.
            command.CommandText = """
                ALTER TABLE statistics_consent ADD COLUMN detail INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE statistics_consent ADD COLUMN history INTEGER NOT NULL DEFAULT 30;
                ALTER TABLE requests ADD COLUMN seasons TEXT;
                ALTER TABLE requests ADD COLUMN partial INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE requests ADD COLUMN closed INTEGER NOT NULL DEFAULT 0;
                CREATE TABLE statistics_plays (
                  id INTEGER PRIMARY KEY AUTOINCREMENT, owner TEXT NOT NULL, at INTEGER NOT NULL, kind TEXT NOT NULL,
                  item TEXT NOT NULL, title TEXT NOT NULL, series TEXT, season INTEGER, episode INTEGER,
                  device TEXT NOT NULL, client TEXT NOT NULL, method TEXT NOT NULL, seconds INTEGER NOT NULL
                );
                CREATE INDEX plays_owner ON statistics_plays(owner,at);
                CREATE TABLE arr_connections (
                  service TEXT PRIMARY KEY, address TEXT NOT NULL, protectedKey BLOB NOT NULL, version TEXT,
                  checked INTEGER, failures INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE arr_queue (
                  service TEXT NOT NULL, download TEXT NOT NULL, media TEXT NOT NULL, tmdb INTEGER NOT NULL,
                  title TEXT NOT NULL, state TEXT NOT NULL, percent INTEGER NOT NULL, updated INTEGER NOT NULL,
                  PRIMARY KEY(service,download)
                );
                CREATE INDEX arr_queue_media ON arr_queue(media,tmdb);
                CREATE TABLE activities (
                  id TEXT PRIMARY KEY, binding TEXT NOT NULL REFERENCES devices(binding) ON DELETE CASCADE,
                  media TEXT NOT NULL, tmdb INTEGER NOT NULL, token BLOB NOT NULL, grant BLOB NOT NULL,
                  validUntil INTEGER NOT NULL, started INTEGER NOT NULL, state TEXT, percent INTEGER,
                  lastSent INTEGER NOT NULL DEFAULT 0, sent INTEGER NOT NULL DEFAULT 0, UNIQUE(binding,media,tmdb)
                );
                PRAGMA user_version=6;
                """;
            command.ExecuteNonQuery();
        }

        command.CommandText = "SELECT id, protectedKey FROM installation WHERE singleton=1";
        Guid id;
        using (var row = command.ExecuteReader())
        {
            if (!row.Read()) throw new InvalidDataException();
            id = row.GetGuid(0);
            var raw = protector.Unprotect((byte[])row[1]);
            try { key.ImportPkcs8PrivateKey(raw, out _); }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        tx.Commit();
        var publicKey = key.ExportSubjectPublicKeyInfo();
        return new(id, Convert.ToHexStringLower(SHA256.HashData(publicKey)), Convert.ToBase64String(publicKey));
    }
}
