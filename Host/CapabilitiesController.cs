// SPDX-License-Identifier: GPL-3.0-only
using MediaBrowser.Common;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellycloud.Host;

[ApiController, Authorize, Route("Jellycloud/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CapabilitiesController(IApplicationHost host) : ControllerBase
{
    [HttpGet("capabilities")]
    public IActionResult GetCapabilities()
    {
        if (!Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var user) || user == Guid.Empty ||
            !bool.TryParse(User.FindFirst("Jellyfin-IsApiKey")?.Value, out var apiKey) || apiKey)
            return Forbid();
        if (Plugin.Instance?.Configuration.EnableDiscovery == false) return NotFound();
        return Describe();
    }

    [HttpGet("admin/status"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult GetAdminStatus() => Describe();

    // Counts and states only: no account, device, title or address leaves the server through this.
    [HttpGet("admin/health"), Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult GetHealth()
    {
        if (Plugin.Instance is not { } plugin) return StatusCode(503);
        try
        {
            var summary = plugin.Store().Summary();
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return Ok(new {
                summary.Devices, PushDevices = summary.Active, summary.Queued,
                OldestWaiting = summary.OldestDue == 0 ? 0 : Math.Max(0, now - summary.OldestDue),
                summary.Recent, PausedFor = Math.Max(0, PushService.PauseUntil - now),
                LastRelayStatus = PushService.LastStatus, LastRelayAt = PushService.LastAt, SchemaVersion = 6
            });
        }
        catch (Exception) { return StatusCode(503, new { Code = "device_store_unavailable" }); }
    }

    private IActionResult Describe()
    {
        var plugin = Plugin.Instance;
        if (plugin is null) return StatusCode(503);
        Installation identity;
        try { identity = plugin.GetInstallation(); }
        catch (Exception) { return StatusCode(503, new { Code = "installation_unavailable" }); }
        var features = new List<string> { "diagnostics", "deviceManagement" };
        if (plugin.Configuration.EnablePairing && Request.IsHttps) features.Add("devicePairing");
        if (Request.IsHttps) features.Add("deviceRevocation");
        var settings = plugin.Configuration.EnableSettings && Request.IsHttps;
        if (settings) features.Add("settingsSync");
        if (plugin.Configuration.EnableStatistics && Request.IsHttps)
        {
            features.Add("statistics");
            features.Add("statisticsDetail");   // 0.6: second consent for title, device and method of each playback
        }
        if (plugin.Configuration.EnablePush && Request.IsHttps)
        {
            features.Add("push");
            features.Add("pushRules");
            if (plugin.Configuration.EnableSeerr && plugin.Configuration.WebhookHash.Length == 64)
            {
                features.Add("seerrPush");
                // 0.6: first episodes of a requested series, told from Jellyfin's own library event. Offered only while the
                // Seerr webhook names the requested seasons; without it the app keeps telling them from its own comparison.
                if (plugin.Configuration.SeerrSeasons) features.Add("firstEpisodesPush");
            }
        }
        if (plugin.Configuration is { EnableArr: true, EnableArrApi: true } && Request.IsHttps)
        {
            features.Add("requestProgress");
            if (plugin.Configuration is { EnableActivities: true, EnablePush: true }) features.Add("serverActivities");
        }
        return Ok(new {
            PluginVersion = plugin.Version.ToString(), ServerId = host.SystemId,
            ServerVersion = host.ApplicationVersionString, InstallationId = identity.Id.ToString("D"),
            KeyFingerprint = identity.Fingerprint, PluginPublicKey = identity.PublicKey, ProtocolMin = 1, ProtocolMax = 1,
            Features = features, SettingsSchemas = settings ? new[] { 1 } : Array.Empty<int>(),
            RelayStatus = plugin.Configuration.EnablePush ? "configured" : "disabled"
        });
    }
}
