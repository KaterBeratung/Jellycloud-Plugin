// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellycloud.Host;

public sealed class ArrConnectionRequest
{
    public string? Address { get; set; }
    public string? ApiKey { get; set; }
}

[ApiController, Route("Jellycloud/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WebhookController(IUserManager users) : ControllerBase
{
    [HttpPost("admin/webhook-key"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult Rotate()
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin) return Forbid();
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        plugin.Configuration.WebhookHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("Bearer " + key)));
        plugin.SaveConfiguration();
        return Ok(new { Authorization = "Bearer " + key });
    }

    [AllowAnonymous, HttpPost("seerr"), RequestSizeLimit(16384)]
    public IActionResult Receive([FromBody] JsonElement payload)
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin ||
            plugin.Configuration is not { EnablePush: true, EnableSeerr: true, WebhookHash.Length: 64 } cfg)
            return NotFound();
        var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(Request.Headers.Authorization.ToString()));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Convert.ToHexString(supplied)),
            Encoding.ASCII.GetBytes(cfg.WebhookHash))) return Unauthorized();
        if (payload.ValueKind != JsonValueKind.Object) return BadRequest();
        string? Read(string key) => payload.TryGetProperty(key, out var value) ? value.ToString() : null;
        var kind = Read("notification_type") switch {
            "TEST_NOTIFICATION" or "TEST" => "test",
            "MEDIA_PENDING" => "pending", "MEDIA_AUTO_REQUESTED" or "MEDIA_APPROVED" => "approved",
            "MEDIA_DECLINED" => "declined", "MEDIA_AVAILABLE" => "available", "MEDIA_FAILED" => "failed",
            // Seerr tells an automatically approved request only to its managers. The requester gets no message for it here
            // either, but the request is remembered: its download, its progress and its first episodes belong to that account.
            "MEDIA_AUTO_APPROVED" => "remember", _ => null };
        if (kind is null or "test") return NoContent();
        if (!Guid.TryParse(Read("requestedBy_jellyfinUserId"),out var user) || user == Guid.Empty ||
            users.GetUserById(user) == null || !int.TryParse(Read("request_id"),out var requestId) || requestId <= 0 ||
            !int.TryParse(Read("media_tmdbid"),out var tmdb) || tmdb <= 0 ||
            Read("media_type") is not ("movie" or "tv")) return BadRequest();
        var store = plugin.Store();
        var media = Read("media_type")!;
        if (kind is "pending" or "approved" or "remember")
        {
            // Seasons arrive only when the template contains "{{extra}}" (dashboard). Whether it does is kept, so the app is
            // told about first episodes by this server only when the plugin can tell them correctly.
            var seasons = media == "tv" ? DeviceStore.ParseSeasons(payload) : null;
            store.RememberRequest(user, media, tmdb, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), seasons);
            if (media == "tv" && cfg.SeerrSeasons != (seasons != null))
            {
                cfg.SeerrSeasons = seasons != null;
                plugin.SaveConfiguration();
            }
        }
        else if (kind is "available" or "declined") store.CloseRequest(user, media, tmdb);
        if (kind == "remember") return Accepted();
        store.Enqueue(user,null,kind,$"seerr:{requestId}:{kind}",media:media,tmdb:tmdb);
        return Accepted();
    }

    private static bool Matches(string supplied, string hash) => hash.Length == 64 && CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)))), Encoding.ASCII.GetBytes(hash));

    [HttpPost("admin/arr-key"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult RotateArr()
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin) return Forbid();
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        plugin.Configuration.ArrHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("Bearer " + key)));
        plugin.SaveConfiguration();
        return Ok(new { Authorization = "Bearer " + key });
    }

    // Radarr and Sonarr "Connect" webhooks. The state is kept for administrators; only a download that needs attention is told
    // to the account that requested the title through Seerr, with the existing kind "failed".
    [AllowAnonymous, HttpPost("arr/{service}"), RequestSizeLimit(65536)]
    public IActionResult ReceiveArr(string service, [FromBody] JsonElement payload)
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin || plugin.Configuration is not { EnableArr: true } cfg ||
            service is not ("radarr" or "sonarr")) return NotFound();
        if (!Matches(Request.Headers.Authorization.ToString(), cfg.ArrHash)) return Unauthorized();
        if (DeviceStore.ParseArr(service, payload) is not { } e) return NoContent();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var store = plugin.Store();
        var owners = store.RecordArr(e, now);
        if (cfg is { EnablePush: true, EnableSeerr: true })
            foreach (var owner in owners)
                if (users.GetUserById(owner) != null)
                    store.Enqueue(owner, null, "failed", $"arr:{e.Service}:{e.Tmdb}:{DeviceStore.Day(now)}", media: e.Media, tmdb: e.Tmdb);
        return Accepted();
    }

    // The API key is written once and never read back: no answer of this plugin contains it.
    [HttpPut("admin/arr-connections/{service}"), Authorize(Policy = Policies.RequiresElevation), RequestSizeLimit(1024)]
    public IActionResult Connect(string service, [FromBody] ArrConnectionRequest request)
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin) return Forbid();
        return plugin.Store().SetArrConnection(service, request.Address, request.ApiKey) ? NoContent() : BadRequest();
    }

    [HttpDelete("admin/arr-connections/{service}"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult Disconnect(string service)
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin) return Forbid();
        if (service is not ("radarr" or "sonarr")) return NotFound();
        plugin.Store().RemoveArrConnection(service);
        return NoContent();
    }

    [HttpGet("admin/arr-connections"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult Connections()
    {
        if (!Request.IsHttps || Plugin.Instance is not {} plugin) return Forbid();
        var store = plugin.Store();
        return Ok(new {
            Connections = store.ArrConnections().Select(row => new { row.Service, row.Address, row.Version, row.Checked, row.Failures }).ToArray(),
            Queue = store.ArrQueue().Select(row => new { row.Service, row.Media, row.Tmdb, row.Title, row.State, row.Percent }).ToArray(),
            Activities = store.ActivityCount()
        });
    }

    [HttpGet("admin/arr"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult ArrEvents() => Request.IsHttps && Plugin.Instance is {} plugin
        ? Ok(plugin.Store().ArrEvents().Select(row => new { row.Service, row.Media, row.Tmdb, row.State, row.At }).ToArray())
        : Forbid();
}
