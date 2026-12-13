// SPDX-License-Identifier: GPL-3.0-only
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.Jellycloud.Host;

public sealed class GrantRequest
{
    public string? Grant { get; set; }
    public long Expires { get; set; }
    public byte[]? Signature { get; set; }
}

public sealed class PairRequest { public byte[]? PublicKey { get; set; } }
public sealed class ProofRequest { public byte[]? Signature { get; set; } }
public sealed class RulesRequest { public int Mask { get; set; } }
public sealed class ConsentRequest
{
    public bool Granted { get; set; }
    public int RetentionDays { get; set; }
    /// Second consent (title, device, method of each playback). Absent in a request of an app before 0.6: stays as it is.
    public bool? Detail { get; set; }
    public int? HistoryDays { get; set; }
}
public sealed class ActivityRequest
{
    public string? Media { get; set; }
    public int Tmdb { get; set; }
    public string? Token { get; set; }
    public long Expires { get; set; }
    public byte[]? Signature { get; set; }
}
public sealed class SettingsRequest
{
    public long Revision { get; set; }
    public Guid Operation { get; set; }
    public System.Text.Json.JsonElement Body { get; set; }
}

[ApiController, Authorize, Route("Jellycloud/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DevicesController : ControllerBase
{
    [HttpPost("me/devices/challenge"), RequestSizeLimit(2048)]
    public IActionResult Begin([FromBody] PairRequest request) =>
        Access((db, user, session) => {
            if (request.PublicKey is not { Length: 91 } key || !DeviceStore.ValidKey(key)) return BadRequest();
            var issued = db.Begin(user, session, key, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            return issued is null ? Conflict() : Ok(new {
                BindingId = issued.BindingId.ToString("D"), InstallationId = issued.InstallationId.ToString("D"),
                issued.Message, issued.ExpiresAt, issued.PluginPublicKey
            });
        }, pairing: true);

    [HttpPut("me/devices/{binding:guid}"), RequestSizeLimit(2048)]
    public IActionResult Finish(Guid binding, [FromBody] ProofRequest request) =>
        Access((db, user, session) => request.Signature is { Length: 64 } signature &&
            db.Finish(user, session, binding, signature, DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                ? NoContent() : Conflict(), pairing: true);

    [HttpPut("me/devices/{binding:guid}/push"), RequestSizeLimit(4096)]
    public IActionResult Enable(Guid binding, [FromBody] GrantRequest request) =>
        Access((db,user,_) => Plugin.Instance?.Configuration.EnablePush == true &&
            request.Grant is {} grant && request.Signature is {} sig && db.Enable(user,binding,grant,request.Expires,sig)
                ? NoContent() : Conflict());

    [HttpDelete("me/devices/{binding:guid}/push")]
    public IActionResult Disable(Guid binding) => Access((db,user,_) => {
        db.Disable(user,binding);
        return NoContent();
    });

    [HttpPut("me/devices/{binding:guid}/rules"), RequestSizeLimit(256)]
    public IActionResult Rules(Guid binding, [FromBody] RulesRequest request) =>
        Access((db,user,_) => db.Rules(user,binding,request.Mask) ? NoContent() : Conflict());

    // Signed by the device key before the app forgets it. Works without a session, so a logout without network can still
    // remove the binding later. The answer never tells whether the binding existed.
    [AllowAnonymous, HttpPost("devices/{binding:guid}/revoke"), RequestSizeLimit(512)]
    public IActionResult RevokeSigned(Guid binding, [FromBody] ProofRequest request)
    {
        if (!Request.IsHttps) return NotFound();
        if (request.Signature is not { Length: 64 } signature) return BadRequest();
        if (Plugin.Instance is not { } plugin) return StatusCode(503);
        try { plugin.Store().Revoke(binding, signature); }
        catch (Exception e) when (e is IOException or SqliteException or CryptographicException or
            InvalidOperationException or UnauthorizedAccessException or InvalidDataException)
        {
            return StatusCode(503, new { Code = "device_store_unavailable" });
        }
        return NoContent();
    }

    private IActionResult Settings(Func<DeviceStore, Guid, IActionResult> action) => Access((db,user,_) =>
        Plugin.Instance?.Configuration.EnableSettings == true ? action(db,user) : NotFound());

    private static object Describe(StoredSettings row) => new {
        row.Revision, row.Updated, Body = System.Text.Json.JsonDocument.Parse(row.Body).RootElement
    };

    [HttpGet("me/settings/{schema:int}")]
    public IActionResult ReadSettings(int schema) => Settings((db,user) =>
        db.Settings(user,schema) is { } row ? Ok(Describe(row)) : NotFound());

    [HttpPut("me/settings/{schema:int}"), RequestSizeLimit(DeviceStore.SettingsLimit + 512)]
    public IActionResult WriteSettings(int schema, [FromBody] SettingsRequest request) => Settings((db,user) => {
        if (request.Body.ValueKind != System.Text.Json.JsonValueKind.Object) return BadRequest();
        var (result, current) = db.Store(user, schema, request.Revision, request.Operation, request.Body.GetRawText(),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return result switch {
            DeviceStore.SettingsWrite.Stored => Ok(new { current!.Revision, current.Updated }),
            DeviceStore.SettingsWrite.Conflict => current is null ? Conflict(new { Revision = 0 }) : Conflict(Describe(current)),
            _ => BadRequest()
        };
    });

    [HttpDelete("me/settings/{schema:int}")]
    public IActionResult ClearSettings(int schema) => Settings((db,user) => {
        db.ClearSettings(user,schema);
        return NoContent();
    });

    private IActionResult Statistics(Func<DeviceStore, Guid, int, IActionResult> action) => Access((db,user,_) =>
        Plugin.Instance?.Configuration is { EnableStatistics: true } config ? action(db,user,config.StatisticsRetentionDays) : NotFound());

    // Day as an ISO date in UTC: sums only. `History` stays empty unless the account also agreed to the detail; an app before
    // 0.6 ignores the added fields.
    [HttpGet("me/statistics")]
    public IActionResult ReadStatistics() => Statistics((db,user,limit) => {
        var consent = db.Consent(user,limit);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return Ok(new {
            Consent = consent.Granted, consent.RetentionDays, MaxRetentionDays = DeviceStore.Retention(limit),
            consent.Detail, consent.HistoryDays,
            Days = db.Statistics(user,limit,now).Select(row => new {
                Day = DateTimeOffset.FromUnixTimeSeconds(row.Day * 86400).ToString("yyyy-MM-dd"), row.Kind, row.Seconds, row.Plays
            }).ToArray(),
            History = db.Plays(user,limit,now).Select(row => new {
                row.At, row.Kind, row.Item, row.Title, row.Series, row.Season, row.Episode, row.Device, row.Client, row.Method, row.Seconds
            }).ToArray()
        });
    });

    [HttpPut("me/statistics/consent"), RequestSizeLimit(256)]
    public IActionResult WriteConsent([FromBody] ConsentRequest request) => Statistics((db,user,limit) => {
        var current = db.Consent(user,limit);
        db.SetConsent(user, request.Granted, Math.Min(DeviceStore.Retention(request.RetentionDays), DeviceStore.Retention(limit)),
            request.Detail ?? current.Detail, request.HistoryDays ?? current.HistoryDays);
        return NoContent();
    });

    // Works with statistics switched off on the server too: deleting one's own data never depends on a server option.
    [HttpDelete("me/statistics")]
    public IActionResult ClearStatistics() => Access((db,user,_) => {
        db.SetConsent(user,false,0);
        return NoContent();
    });

    private static bool Progressing => Plugin.Instance?.Configuration is { EnableArr: true, EnableArrApi: true };

    // Only for a title the account itself requested through Seerr in the last 30 days: nobody learns what others download.
    [HttpGet("me/requests/{media}/{tmdb:int}/progress")]
    public IActionResult Progress(string media, int tmdb) => Access((db,user,_) => {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!Progressing || media is not ("movie" or "tv") || !db.Requested(user,media,tmdb,now)) return NotFound();
        return db.Progress(media,tmdb,now) is { } row ? Ok(new { row.State, row.Percent, row.Updated }) : NoContent();
    });

    // The device hands over the push token of one Live Activity it started itself, signed with its device key.
    [HttpPut("me/devices/{binding:guid}/activities"), RequestSizeLimit(2048)]
    public IActionResult StartActivity(Guid binding, [FromBody] ActivityRequest request) => Access((db,user,_) =>
        Progressing && Plugin.Instance?.Configuration is { EnableActivities: true, EnablePush: true } &&
        db.StartActivity(user, binding, request.Media ?? "", request.Tmdb, request.Token, request.Expires, request.Signature,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is { } id ? Ok(new { Id = id }) : Conflict());

    // Works with the options switched off too: ending one's own activity never depends on a server option.
    [HttpDelete("me/devices/{binding:guid}/activities/{id}")]
    public IActionResult EndActivity(Guid binding, string id) => Access((db,user,_) => {
        if (id.Length == 32 && id.All(char.IsAsciiHexDigitLower)) db.EndActivity(user,binding,id);
        return NoContent();
    });

    [HttpGet("me/devices/{binding:guid}/events/{id:guid}")]
    public IActionResult Event(Guid binding, Guid id) => Access((db,user,_) => {
        var job = db.Jobs(user,binding,id).SingleOrDefault();
        return job == null ? NotFound() : Ok(new { ItemId = job.ItemId?.ToString("D"), job.MediaType, job.TmdbId });
    });

    [Authorize(Policy = Policies.RequiresElevation), HttpPost("admin/devices/{binding:guid}/test")]
    public IActionResult Test(Guid binding) => Access((db,_,_) => Plugin.Instance?.Configuration.EnablePush == true &&
        db.Enqueue(null,binding,"test","test:" + DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60) == 1 ? Accepted() : Conflict());

    // Jellyfin serializes Guid without separators. CryptoKit clients require canonical UUID strings.
    private static object Rows(IEnumerable<DeviceSummary> rows) => rows.Select(row => new {
        BindingId = row.BindingId.ToString("D"), UserId = row.UserId.ToString("D"), row.RegisteredAt, row.PushUntil
    }).ToArray();

    [HttpGet("me/devices")]
    public IActionResult Mine() => Access((db, user, _) => Ok(Rows(db.List(user))));

    [HttpDelete("me/devices/{binding:guid}")]
    public IActionResult Remove(Guid binding) => Access((db, user, _) => {
        db.Remove(user, binding);
        return NoContent();
    });

    [HttpGet("admin/devices"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult AllDevices() => Access((db, _, _) => Ok(Rows(db.List(null))));

    [HttpDelete("admin/devices/{binding:guid}"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult Revoke(Guid binding) => Access((db, _, _) => {
        db.Remove(null, binding);
        return NoContent();
    });

    private IActionResult Access(Func<DeviceStore, Guid, string, IActionResult> action, bool pairing = false)
    {
        if (!Request.IsHttps ||
            !Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var user) || user == Guid.Empty ||
            !bool.TryParse(User.FindFirst("Jellyfin-IsApiKey")?.Value, out var apiKey) || apiKey ||
            User.FindFirst("Jellyfin-Token")?.Value is not { Length: > 0 } session) return Forbid();
        var plugin = Plugin.Instance;
        if (plugin is null) return StatusCode(503);
        if (pairing && (!plugin.Configuration.EnableDiscovery || !plugin.Configuration.EnablePairing)) return Forbid();
        try { return action(new DeviceStore(plugin.DataFolderPath, plugin.GetInstallation()), user, session); }
        catch (Exception e) when (e is IOException or SqliteException or CryptographicException or
            InvalidOperationException or UnauthorizedAccessException or InvalidDataException)
        {
            return StatusCode(503, new { Code = "device_store_unavailable" });
        }
    }
}
