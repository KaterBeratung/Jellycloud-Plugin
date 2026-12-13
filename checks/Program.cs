// SPDX-License-Identifier: GPL-3.0-only
using Jellyfin.Plugin.Jellycloud.Host;
using System.Security.Cryptography;

var folder = Directory.CreateTempSubdirectory("jellycloud-").FullName;
try
{
    var installation = Installation.Open(folder);
    // Recreate the 0.1 schema without touching the original identity.
    using (var db = new Microsoft.Data.Sqlite.SqliteConnection(
        new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder {
            DataSource = Path.Combine(folder, "installation.db"), Pooling = false
        }.ToString()))
    {
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DROP TABLE activities; DROP TABLE arr_queue; DROP TABLE arr_connections; DROP TABLE statistics_plays; DROP TABLE statistics; DROP TABLE statistics_consent; DROP TABLE requests; DROP TABLE arr_events; DROP TABLE settings; DROP TABLE deliveries; DROP TABLE devices; PRAGMA user_version=1;";
        cmd.ExecuteNonQuery();
    }
    Check(Installation.Open(folder) == installation);
    var store = new DeviceStore(folder, installation);
    var user = Guid.NewGuid();
    var other = Guid.NewGuid();
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pub = key.ExportSubjectPublicKeyInfo();
    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var challenge = store.Begin(user, "session", pub, now)!;
    byte[] Sign(DeviceChallenge c) => key.SignData(Convert.FromBase64String(c.Message), HashAlgorithmName.SHA256);
    var proof = Sign(challenge);
    bool Finish(Guid owner, string session, byte[] signature) =>
        store.Finish(owner, session, challenge.BindingId, signature, now);
    void Check(bool ok) { if (!ok) throw new Exception("Device isolation failed"); }
    Check(!Finish(other, "session", proof));
    Check(!Finish(user, "other", proof));
    Check(!Finish(user, "session", new byte[64]));
    Check(Finish(user, "session", proof));
    Check(!Finish(user, "session", proof));
    Check(Installation.Open(folder) == installation);
    Check(store.List(other).Count == 0 && store.List(user).Count == 1);
    var binding = challenge.BindingId;
    var grant = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(256));
    var until = now + 3600;
    var proofText = $"Jellycloud.Grant.v1\n{binding:D}\n{grant}\n{until}";
    var signed = key.SignData(System.Text.Encoding.ASCII.GetBytes(proofText), HashAlgorithmName.SHA256);
    Check(!store.Enable(other,binding,grant,until,signed));
    Check(!store.Enable(user,binding,grant,until+1,signed));
    Check(store.Enable(user,binding,grant,until,signed));
    Check(!store.Enable(user,binding,grant,until,signed));
    Check(store.Enqueue(other,null,"available","a") == 0);
    Check(store.Enqueue(user,null,"available","a",media:"movie",tmdb:123) == 1);
    Check(store.Enqueue(user,null,"available","a",media:"movie",tmdb:123) == 0);
    var reopened = new DeviceStore(folder, Installation.Open(folder));
    var job = reopened.Jobs().Single();
    Check(reopened.Jobs(other,binding,Guid.Parse(job.Id)).Count == 0);
    using var document = System.Text.Json.JsonDocument.Parse(reopened.Signed(job)!);
    var payload = document.RootElement;
    Check(payload.GetProperty("grant").GetString() == grant);
    Check(!payload.TryGetProperty("tmdb",out _));
    var message = $"Jellycloud.Send.v1\nPOST\n/v1/send\n{binding:D}\n{grant}\n{job.Id}\navailable\n{payload.GetProperty("timestamp").GetInt64()}\n{job.Expires}";
    using var verify = ECDsa.Create();
    verify.ImportSubjectPublicKeyInfo(Convert.FromBase64String(installation.PublicKey),out _);
    Check(verify.VerifyData(System.Text.Encoding.ASCII.GetBytes(message),
        payload.GetProperty("signature").GetBytesFromBase64(),HashAlgorithmName.SHA256));
    reopened.Complete(job,"queued",120);
    Check(reopened.Jobs().Count == 0);
    reopened.Disable(other,binding);
    Check(reopened.Signed(job) != null);
    reopened.Disable(user,binding);
    Check(reopened.Signed(job) == null && !store.Enable(user,binding,grant,until,signed));
    store.Remove(other, challenge.BindingId);
    Check(store.List(null).Count == 1);
    store.Remove(user, challenge.BindingId);
    Check(store.List(null).Count == 0);
    var expired = store.Begin(user, "session", pub, now)!;
    Check(!store.Finish(user, "session", expired.BindingId, Sign(expired), now + 300));
    Check(store.Begin(user, "session", pub, now + 300) != null);
    Check(store.Begin(user, "session", pub, now + 300) == null);
    for (var i = 1; i <= 4; i++)
    {
        using var device = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var next = store.Begin(user, "session", device.ExportSubjectPublicKeyInfo(), now + 300);
        Check((next != null) == (i < 4));
    }
    Check(!DeviceStore.ValidKey(new byte[91]));

    // Offline revocation: only the device key removes its own binding, repeatable, without a session.
    using var keyA = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var keyB = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Guid Pair(ECDsa device, Guid owner, long at)
    {
        var c = store.Begin(owner, "s", device.ExportSubjectPublicKeyInfo(), at)!;
        Check(store.Finish(owner, "s", c.BindingId, device.SignData(Convert.FromBase64String(c.Message), HashAlgorithmName.SHA256), at));
        return c.BindingId;
    }
    var owner2 = Guid.NewGuid();
    var a = Pair(keyA, owner2, now);
    var b = Pair(keyB, owner2, now);
    byte[] Revocation(ECDsa device, Guid id, Guid? install = null) =>
        device.SignData(DeviceStore.RevocationMessage(install ?? installation.Id, id), HashAlgorithmName.SHA256);
    Check(!store.Revoke(a, new byte[64]));
    Check(!store.Revoke(a, Revocation(keyB, a)));
    Check(!store.Revoke(a, Revocation(keyA, b)));
    Check(!store.Revoke(a, Revocation(keyA, a, Guid.NewGuid())));
    Check(store.List(owner2).Count == 2);
    Check(store.Revoke(a, Revocation(keyA, a)));
    Check(!store.Revoke(a, Revocation(keyA, a)));
    Check(store.List(owner2).Single().BindingId == b);

    // Rules per device, burst limit for library scans, grant dropped after the relay reports it gone.
    string Grant(ECDsa device, Guid id, Guid owner, long until)
    {
        var g = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(256));
        var text = $"Jellycloud.Grant.v1\n{id:D}\n{g}\n{until}";
        Check(store.Enable(owner, id, g, until, device.SignData(System.Text.Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256)));
        return g;
    }
    Grant(keyB, b, owner2, until);
    Check(store.List(owner2).Single().PushUntil == until);
    Check(!store.Rules(other, b, 1) && !store.Rules(owner2, b, 512) && store.Rules(owner2, b, 1 | 32));
    Check(store.Enqueue(owner2, null, "approved", "r1", media: "movie", tmdb: 1) == 0);
    Check(store.Enqueue(owner2, null, "available", "r2", media: "movie", tmdb: 1) == 1);
    Check(store.Enqueue(null, null, "series", "s1", Guid.NewGuid()) == 0);
    Check(store.Enqueue(null, b, "test", "t1") == 1);
    for (var i = 0; i < 8; i++)
        Check(store.Enqueue(null, null, "movie", "m" + i, Guid.NewGuid()) == (i < 5 ? 1 : 0));
    var health = store.Summary();
    Check(health.Devices == 1 && health.Active == 1 && health.Queued == 7 && health.Recent["queued"] == 7);
    store.Expire(b);
    Check(store.Summary() is { Active: 0, Queued: 0 } && store.List(owner2).Single().PushUntil == 0);
    Grant(keyB, b, owner2, until + 60);   // the device renews with a later grant after the old one was dropped

    // Settings: revision, idempotent repeat, conflict, isolation between accounts, limits.
    var op = Guid.NewGuid();
    Check(store.Settings(owner2, 1) == null);
    Check(store.Store(owner2, 1, 1, op, "{}", now).Result == DeviceStore.SettingsWrite.Conflict);
    Check(store.Store(owner2, 2, 0, op, "{}", now).Result == DeviceStore.SettingsWrite.Invalid);
    Check(store.Store(owner2, 1, 0, op, "[]", now).Result == DeviceStore.SettingsWrite.Invalid);
    Check(store.Store(owner2, 1, 0, op, "{\"a\":\"" + new string('x', DeviceStore.SettingsLimit) + "\"}", now).Result == DeviceStore.SettingsWrite.Invalid);
    Check(store.Store(owner2, 1, 0, op, "{\"a\":1}", now) is { Result: DeviceStore.SettingsWrite.Stored, Current.Revision: 1 });
    Check(store.Store(owner2, 1, 0, op, "{\"a\":1}", now) is { Result: DeviceStore.SettingsWrite.Stored, Current.Revision: 1 });
    var clash = store.Store(owner2, 1, 0, Guid.NewGuid(), "{\"a\":2}", now);
    Check(clash is { Result: DeviceStore.SettingsWrite.Conflict, Current.Body: "{\"a\":1}" });
    Check(store.Store(owner2, 1, 1, Guid.NewGuid(), "{\"a\":2}", now + 5) is { Result: DeviceStore.SettingsWrite.Stored, Current.Revision: 2 });
    Check(store.Settings(owner2, 1) is { Revision: 2, Body: "{\"a\":2}" } && store.Settings(other, 1) == null);
    Check(store.Owners().Contains(owner2));
    store.Forget(owner2);
    Check(store.Settings(owner2, 1) == null && store.List(owner2).Count == 0 && !store.Owners().Contains(owner2));

    // Statistics: nothing without consent, sums per day and kind, retention per account within the server's limit, deletion.
    var viewer = Guid.NewGuid();
    Check(store.Consent(viewer, 90) is { Granted: false, RetentionDays: 90 });
    Check(!store.Record(viewer, "movie", 600, now) && store.Statistics(viewer, 90, now).Count == 0);
    store.SetConsent(viewer, true, 30);
    Check(store.Consent(viewer, 90) is { Granted: true, RetentionDays: 30 } && store.Consent(viewer, 14).RetentionDays == 14);
    Check(store.Consent(viewer, 5000).RetentionDays == 30 && DeviceStore.Retention(0) == 90 && DeviceStore.Retention(3) == 7);
    Check(store.Record(viewer, "movie", 600, now) && store.Record(viewer, "movie", 300, now) && store.Record(viewer, "episode", 1200, now));
    Check(!store.Record(viewer, "movie", 29, now) && !store.Record(viewer, "movie", 86401, now) && !store.Record(viewer, "music", 600, now));
    Check(!store.Record(other, "movie", 600, now));
    Check(store.Record(viewer, "movie", 900, now - 20 * 86400) && store.Record(viewer, "movie", 900, now - 40 * 86400));
    var days = store.Statistics(viewer, 90, now);
    Check(days.Count == 3 && days.Single(d => d.Day == DeviceStore.Day(now) && d.Kind == "movie") is { Seconds: 900, Plays: 2 });
    Check(days.Single(d => d.Kind == "episode") is { Seconds: 1200, Plays: 1 } && store.Statistics(other, 90, now).Count == 0);
    Check(store.Statistics(viewer, 14, now).Count == 2);   // the server's limit hides older days at once
    Check(store.PruneStatistics(90, now) == 1 && store.Statistics(viewer, 90, now).Count == 3);
    Check(store.PruneStatistics(14, now) == 1 && store.Statistics(viewer, 90, now).Count == 2);
    Check(store.Owners().Contains(viewer));
    store.SetConsent(viewer, false, 0);
    Check(store.Consent(viewer, 90).Granted == false && store.Statistics(viewer, 90, now).Count == 0 && !store.Owners().Contains(viewer));
    store.SetConsent(viewer, true, 90);
    Check(store.Statistics(viewer, 90, now).Count == 0);   // withdrawn sums do not come back
    Check(store.Record(viewer, "movie", 600, now));
    store.Forget(viewer);
    Check(!store.Consent(viewer, 90).Granted && !store.Record(viewer, "movie", 600, now));

    // Detail (0.6, prepared on 13.12., not yet run): a second consent; without it no title, device or method is kept.
    var film = new PlayDetail(Guid.NewGuid(), "Sintel", null, null, null, "Wohnzimmer", "Jellycloud", "direct");
    var show = new PlayDetail(Guid.NewGuid(), "Pilot", "Serie", 1, 2, new string('g', 100), "Jellycloud", "seltsam");
    store.SetConsent(viewer, true, 60);
    Check(store.Consent(viewer, 90) is { Granted: true, Detail: false, HistoryDays: 30 });
    Check(store.Record(viewer, "movie", 600, now, film) && store.Plays(viewer, 90, now).Count == 0);
    store.SetConsent(viewer, true, 60, true, 14);
    Check(store.Consent(viewer, 90) is { Detail: true, HistoryDays: 14 } && store.Consent(viewer, 7).HistoryDays == 7);
    Check(store.Record(viewer, "movie", 600, now - 100, film) && store.Record(viewer, "episode", 1200, now, show));
    Check(store.Record(viewer, "movie", 900, now - 10 * 86400, film) && store.Record(viewer, "movie", 900, now - 20 * 86400, film));
    Check(!store.Record(other, "movie", 600, now, film) && store.Plays(other, 90, now).Count == 0);
    var plays = store.Plays(viewer, 90, now);
    Check(plays.Count == 3 && plays[0] is { Kind: "episode", Title: "Pilot", Series: "Serie", Season: 1, Episode: 2, Method: "unknown", Seconds: 1200 });
    Check(plays[0].Device.Length == 64 && plays[1] is { Title: "Sintel", Series: null, Device: "Wohnzimmer", Method: "direct" });
    Check(store.Statistics(viewer, 90, now).Sum(d => d.Plays) == 5);   // the sums count every playback, with or without detail
    store.PruneStatistics(90, now);
    store.SetConsent(viewer, true, 60, true, 60);
    Check(store.Plays(viewer, 90, now).Count == 3);   // rows older than the 14 days are gone for good
    store.SetConsent(viewer, true, 60, false, 60);
    Check(store.Plays(viewer, 90, now).Count == 0 && store.Statistics(viewer, 90, now).Count > 0);   // second consent back: detail deleted, sums stay
    store.SetConsent(viewer, true, 60, true, 30);
    Check(store.Plays(viewer, 90, now).Count == 0 && store.Record(viewer, "movie", 600, now, film));
    store.SetConsent(viewer, false, 0);
    store.SetConsent(viewer, true, 60, true, 30);
    Check(store.Plays(viewer, 90, now).Count == 0);   // withdrawn detail does not come back
    Check(store.Record(viewer, "movie", 600, now, film));
    store.Forget(viewer);
    store.SetConsent(viewer, true, 60, true, 30);
    Check(store.Plays(viewer, 90, now).Count == 0);
    store.Forget(viewer);
    Check(DeviceStore.Method("DirectPlay", null, null) == "direct" && DeviceStore.Method("DirectStream", null, null) == "stream");
    Check(DeviceStore.Method("Transcode", null, null) == "transcode" && DeviceStore.Method(null, null, null) == "unknown");
    Check(DeviceStore.Method("DirectPlay", false, true) == "transcode" && DeviceStore.Method("Transcode", true, false) == "stream");
    Check(DeviceStore.Worse("direct", "transcode") == "transcode" && DeviceStore.Worse("stream", "direct") == "stream" && DeviceStore.Worse("unknown", "direct") == "direct");
    var watch = new PlayClock();
    watch.Report("k", false, 100, "direct");
    watch.Report("k", false, 110, "transcode");
    watch.Report("k", true, 120, "direct");
    Check(watch.Stop("k", 500, out var played) == 20 && played == "transcode" && watch.Stop("k", 500, out played) == 0 && played == "unknown");

    // Play clock: paused time and long gaps do not count, an unknown stop counts nothing.
    var clock = new PlayClock();
    clock.Report("a", false, 100); clock.Report("a", false, 110); clock.Report("a", true, 120);
    clock.Report("a", false, 500); clock.Report("a", false, 510);
    Check(clock.Stop("a", 515) == 35 && clock.Stop("a", 600) == 0 && clock.Stop("x", 1) == 0);
    clock.Report("b", false, 100);
    Check(clock.Stop("b", 4000) == PlayClock.Gap);
    clock.Report("c", false, 100); clock.Forget(200);
    Check(clock.Stop("c", 101) == 0);

    // Radarr and Sonarr: only known events with a TMDB id count, the latest state wins, only requesters hear about "attention".
    static System.Text.Json.JsonElement Json(string text) => System.Text.Json.JsonDocument.Parse(text).RootElement.Clone();
    Check(DeviceStore.ParseArr("radarr", Json("{\"eventType\":\"Grab\",\"movie\":{\"tmdbId\":603,\"title\":\"x\"}}")) is { Media: "movie", Tmdb: 603, State: "grabbed" });
    Check(DeviceStore.ParseArr("sonarr", Json("{\"eventType\":\"ManualInteractionRequired\",\"series\":{\"tmdbId\":1399,\"tvdbId\":1}}")) is { Media: "tv", Tmdb: 1399, State: "attention" });
    Check(DeviceStore.ParseArr("sonarr", Json("{\"eventType\":\"Download\",\"series\":{\"tvdbId\":1}}")) == null);
    Check(DeviceStore.ParseArr("radarr", Json("{\"eventType\":\"Test\",\"movie\":{\"tmdbId\":1}}")) == null);
    Check(DeviceStore.ParseArr("radarr", Json("{\"eventType\":\"Grab\",\"movie\":{\"tmdbId\":\"603\"}}")) == null);
    Check(DeviceStore.ParseArr("radarr", Json("{\"eventType\":\"Grab\",\"series\":{\"tmdbId\":603}}")) == null);
    Check(DeviceStore.ParseArr("lidarr", Json("{\"eventType\":\"Grab\",\"movie\":{\"tmdbId\":603}}")) == null && DeviceStore.ParseArr("radarr", Json("[]")) == null);
    var asker = Guid.NewGuid();
    store.RememberRequest(asker, "movie", 603, now);
    store.RememberRequest(asker, "movie", 603, now);
    store.RememberRequest(other, "tv", 603, now);
    store.RememberRequest(other, "movie", 604, now - 31 * 86400);
    Check(store.RecordArr(new("radarr", "movie", 603, "grabbed"), now).Count == 0);
    Check(store.RecordArr(new("radarr", "movie", 603, "attention"), now + 5).SequenceEqual([asker]));
    Check(store.RecordArr(new("radarr", "movie", 604, "attention"), now).Count == 0);   // request too old
    Check(store.RecordArr(new("sonarr", "tv", 9, "imported"), now + 9).Count == 0);
    var arr = store.ArrEvents();
    Check(arr.Count == 3 && arr[0] is { Service: "sonarr", State: "imported" } && arr.Single(r => r.Tmdb == 603).State == "attention");
    store.PruneArr(now + 15 * 86400);
    Check(store.ArrEvents().Count == 0 && store.RecordArr(new("radarr", "movie", 603, "attention"), now + 15 * 86400).Count == 1);
    store.Forget(asker);
    Check(store.RecordArr(new("radarr", "movie", 603, "attention"), now).Count == 0);
    store.PruneArr(now + 31 * 86400);
    Check(store.RecordArr(new("sonarr", "tv", 603, "attention"), now + 31 * 86400).Count == 0);
    // 0.6 (prepared on 13.12.2026, not run yet): first episodes of a requested series, and requests Seerr has closed.
    Check(DeviceStore.ParseSeasons(Json("{\"extra\":[{\"name\":\"Requested Seasons\",\"value\":\"2, 1, 2\"}]}")) == ",1,2,");
    Check(DeviceStore.ParseSeasons(Json("{\"extra\":[]}")) == null && DeviceStore.ParseSeasons(Json("{}")) == null &&
        DeviceStore.ParseSeasons(Json("{\"extra\":[{\"name\":\"Requested Seasons\",\"value\":\"1, x\"}]}")) == null &&
        DeviceStore.ParseSeasons(Json("{\"extra\":\"{{extra}}\"}")) == null);
    var fan = Guid.NewGuid();
    store.RememberRequest(fan, "tv", 1399, now, ",2,");
    store.RememberRequest(other, "tv", 1399, now);                      // seasons unknown: never told
    Check(store.FirstEpisodes(1399, 1, now, _ => true).Count == 0);     // season not asked for
    Check(store.FirstEpisodes(1399, 2, now, _ => false).Count == 0);    // may not see it: stays untold
    Check(store.FirstEpisodes(1399, 2, now, _ => true).SequenceEqual([fan]));
    Check(store.FirstEpisodes(1399, 2, now, _ => true).Count == 0);     // once per request
    store.RememberRequest(fan, "tv", 1399, now, ",3,");                 // further seasons while open: already told
    Check(store.FirstEpisodes(1399, 3, now, _ => true).Count == 0);
    Check(store.RecordArr(new("sonarr", "tv", 1399, "attention"), now).SequenceEqual([fan, other]) ||
        store.RecordArr(new("sonarr", "tv", 1399, "attention"), now).SequenceEqual([other, fan]));
    store.CloseRequest(fan, "tv", 1399);
    Check(store.RecordArr(new("sonarr", "tv", 1399, "attention"), now).SequenceEqual([other]));   // no "failed" after "available"
    Check(store.FirstEpisodes(1399, 2, now, _ => true).Count == 0);
    store.RememberRequest(fan, "tv", 1399, now, ",4,");                 // a new request after "available" starts over
    Check(store.FirstEpisodes(1399, 2, now, _ => true).Count == 0 && store.FirstEpisodes(1399, 14, now, _ => true).Count == 0);
    Check(store.FirstEpisodes(1399, 4, now, _ => true).SequenceEqual([fan]));
    Check(store.FirstEpisodes(1399, 4, now + 31 * 86400, _ => true).Count == 0);
    // 0.6 (prepared on 13.12.2026, not run yet): "partial" only reaches a device that asked for it with bit 256. A device
    // without rules and one with the full older mask 255 tell first episodes themselves and must not get them twice.
    using var keyQuiet = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var keyOlder = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var keyAsking = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var quiet = Pair(keyQuiet, fan, now);
    var older = Pair(keyOlder, fan, now);
    var asking = Pair(keyAsking, fan, now);
    Grant(keyQuiet, quiet, fan, until);
    Grant(keyOlder, older, fan, until);
    Grant(keyAsking, asking, fan, until);
    Check(store.Rules(fan, older, 255) && store.Rules(fan, asking, 255 | 256));
    Check(store.Enqueue(fan, quiet, "partial", "p-quiet", media: "tv", tmdb: 1399, delay: 600) == 0);
    Check(store.Enqueue(fan, older, "partial", "p-older", media: "tv", tmdb: 1399, delay: 600) == 0);
    Check(store.Enqueue(fan, null, "partial", "p-all", media: "tv", tmdb: 1399, delay: 600) == 1);
    Check(store.Jobs().All(j => j.Kind != "partial"));                  // waits its ten minutes
    Check(store.Enqueue(fan, null, "available", "p-available", media: "tv", tmdb: 1399) == 3);   // other kinds are unchanged
    Check(store.Rules(fan, asking, 255));                               // the app deselected "first episodes"
    Check(store.Enqueue(fan, null, "partial", "p-off", media: "tv", tmdb: 1399, delay: 600) == 0);
    store.Forget(fan);
    // 0.6 (prepared on 13.12.2026, not run yet): connection to Radarr and Sonarr, queue, progress and Live Activities.
    Check(DeviceStore.ArrAddress("https://radarr.example.org/radarr/") is { AbsolutePath: "/radarr" });
    Check(DeviceStore.ArrAddress("http://radarr:7878") != null && DeviceStore.ArrAddress("http://192.168.1.5:8989") != null &&
        DeviceStore.ArrAddress("http://127.0.0.1:7878") != null && DeviceStore.ArrAddress("http://localhost:7878") != null);
    Check(DeviceStore.ArrAddress("http://radarr.example.org") == null && DeviceStore.ArrAddress("http://8.8.8.8:7878") == null &&
        DeviceStore.ArrAddress("https://user:pass@radarr.example.org") == null && DeviceStore.ArrAddress("https://a.example/?x=1") == null &&
        DeviceStore.ArrAddress("ftp://radarr") == null && DeviceStore.ArrAddress("radarr:7878") == null && DeviceStore.ArrAddress("") == null);
    Check(DeviceStore.ArrKey(new string('a', 32)) && !DeviceStore.ArrKey("short") && !DeviceStore.ArrKey(new string('a', 31) + "\n"));
    Check(!store.SetArrConnection("lidarr", "https://x.example", new string('a', 32)) &&
        !store.SetArrConnection("radarr", "http://radarr.example.org", new string('a', 32)) &&
        store.SetArrConnection("radarr", "http://radarr:7878/", new string('a', 32)));
    Check(store.ArrConnections() is [{ Service: "radarr", Address: "http://radarr:7878", Version: null, Failures: 0 }]);
    Check(store.ArrSecret("radarr") is { Key: var stored } && stored == new string('a', 32) && store.ArrSecret("sonarr") == null);
    // The key is not in the database in clear text
    Check(!File.ReadAllText(Path.Combine(folder, "installation.db"), System.Text.Encoding.Latin1).Contains(new string('a', 32)));
    store.ArrChecked("radarr", false, null, now);
    store.ArrChecked("radarr", false, null, now);
    Check(store.ArrConnections()[0].Failures == 2);
    store.ArrChecked("radarr", true, "5.14.0.9383", now);
    Check(store.ArrConnections()[0] is { Failures: 0, Version: "5.14.0.9383" });
    var page = Json("""
        {"page":1,"records":[
          {"downloadId":"A1","status":"downloading","trackedDownloadState":"downloading","trackedDownloadStatus":"ok","size":1000,"sizeleft":250,"movie":{"tmdbId":603,"title":"Matrix"}},
          {"downloadId":"A2","status":"completed","trackedDownloadState":"importPending","trackedDownloadStatus":"warning","size":10,"sizeleft":0,"movie":{"tmdbId":604,"title":"Reloaded"}},
          {"downloadId":"A3","status":"completed","trackedDownloadState":"importing","trackedDownloadStatus":"ok","size":10,"sizeleft":0,"movie":{"tmdbId":605,"title":"Revolutions"}},
          {"id":7,"status":"queued","size":0,"sizeleft":0,"movie":{"tmdbId":606,"title":"Resurrections"}},
          {"downloadId":"A5","status":"downloading","size":5,"sizeleft":1,"movie":{"title":"ohne Nummer"}},
          {"downloadId":"A6","status":"downloading","size":5,"sizeleft":1}
        ]}
        """);
    var queue = DeviceStore.ParseQueue("radarr", page)!;
    Check(queue.Count == 4 && queue[0] is { Download: "A1", Media: "movie", Tmdb: 603, State: "downloading", Percent: 75 } &&
        queue[1].State == "attention" && queue[2] is { State: "importing", Percent: 100 } && queue[3] is { Download: "row:7", State: "queued", Percent: 0 });
    Check(DeviceStore.ParseQueue("radarr", Json("[]")) == null && DeviceStore.ParseQueue("lidarr", page) == null &&
        DeviceStore.ParseQueue("sonarr", page)!.Count == 0);
    store.ReplaceQueue("radarr", queue, now);
    Check(store.ArrQueue().Count == 4 && store.Progress("movie", 603, now) is { State: "downloading", Percent: 75 });
    Check(store.Progress("movie", 603, now + 1000) == null || store.Progress("movie", 603, now + 1000)!.State != "downloading");   // stale queue
    Check(store.Progress("tv", 603, now) == null && store.Progress("movie", 999, now) == null);
    store.ReplaceQueue("radarr", [], now);
    Check(store.ArrQueue().Count == 0);
    Check(ArrServiceWait(0) == 60 && ArrServiceWait(1) == 120 && ArrServiceWait(12) == 3600);
    // Steps of a Live Activity: first state at once, a percentage every five minutes, never twice a minute, end on import
    var until = now + DeviceStore.ActivityLifetime;
    Check(DeviceStore.ActivityStep(null, null, 0, 0, 0, until, now) == null);
    Check(DeviceStore.ActivityStep(new("downloading", 10, now), null, 0, 0, 0, until, now) is { Event: "update", State: "downloading", Percent: 10 });
    Check(DeviceStore.ActivityStep(new("downloading", 30, now), "downloading", 10, now - 200, 1, until, now) == null);
    Check(DeviceStore.ActivityStep(new("downloading", 30, now), "downloading", 10, now - 300, 1, until, now) is { Event: "update", Percent: 30 });
    Check(DeviceStore.ActivityStep(new("attention", 30, now), "downloading", 30, now - 30, 1, until, now) == null);
    Check(DeviceStore.ActivityStep(new("attention", 30, now), "downloading", 30, now - 60, 1, until, now) is { Event: "update", State: "attention" });
    Check(DeviceStore.ActivityStep(new("imported", 100, now), "importing", 100, now - 60, 5, until, now) is { Event: "end", State: "imported" });
    Check(DeviceStore.ActivityStep(new("downloading", 31, now), "downloading", 30, now - 300, DeviceStore.ActivityUpdates - 1, until, now) is { Event: "end" });
    Check(DeviceStore.ActivityStep(null, "downloading", 30, now - 300, 3, now + 100, now) is { Event: "end", State: "downloading", Percent: 30 });
    // Starting one: only the requester, only with a valid device signature and a push grant, at most eight hours
    var activityToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(40));
    Check(DeviceStore.ActivityToken(activityToken) && !DeviceStore.ActivityToken(activityToken.ToUpperInvariant()) && !DeviceStore.ActivityToken("ab"));
    Check(store.StartActivity(Guid.NewGuid(), Guid.NewGuid(), "movie", 603, activityToken, now + 3600, new byte[64], now) == null);
    Check(store.StartActivity(user, challenge.BindingId, "movie", 603, activityToken, now + DeviceStore.ActivityLifetime + 600,
        key.SignData(System.Text.Encoding.ASCII.GetBytes(DeviceStore.ActivityProof(challenge.BindingId, activityToken, now + DeviceStore.ActivityLifetime + 600)),
            HashAlgorithmName.SHA256), now) == null);
    store.RemoveArrConnection("radarr");
    Check(store.ArrConnections().Count == 0 && store.ArrSecret("radarr") == null);
    Console.WriteLine("Device checks passed");
}
finally { Directory.Delete(folder, true); }

// Same rule as ArrService.Wait (the service itself needs the Jellyfin host and is not part of this project).
static long ArrServiceWait(int failures) => failures <= 0 ? 60 : Math.Min(3600, 60L << Math.Min(6, failures));
