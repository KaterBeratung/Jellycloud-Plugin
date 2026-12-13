// SPDX-License-Identifier: GPL-3.0-only
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellycloud.Host;

/// Reads the queues of Radarr and Sonarr (option `EnableArrApi`) and passes the progress on to the Live Activities that
/// devices registered (option `EnableActivities`). Both are off unless an administrator switches them on; without a stored
/// connection nothing is requested anywhere.
internal sealed class ArrService(ILogger<ArrService> log) : BackgroundService
{
    // No redirects: the API key must never follow one to another host. No cookies, no proxy credentials.
    private static readonly HttpClient Arr = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    private static readonly HttpClient Relay = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(18) };
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private long relayPause;

    /// Seconds until the next request to a service: once a minute, after failures up to an hour apart.
    internal static long Wait(int failures) => failures <= 0 ? 60 : Math.Min(3600, 60L << Math.Min(6, failures));

    private static async Task<JsonDocument?> Get(Uri address, string key, string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address.AbsoluteUri.TrimEnd('/') + path));
        request.Headers.Add("X-Api-Key", key);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await Arr.SendAsync(request, token);
        if ((int)response.StatusCode != 200) return null;
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
    }

    private async Task Poll(DeviceStore store, ArrConnection connection, CancellationToken token)
    {
        var reached = false;
        string? version = null;
        try
        {
            if (store.ArrSecret(connection.Service) is not { } secret) return;
            if (connection.Version == null || Now - connection.Checked >= 3600)
            {
                using var status = await Get(secret.Address, secret.Key, "/api/v3/system/status", token);
                if (status != null && status.RootElement.ValueKind == JsonValueKind.Object &&
                    status.RootElement.TryGetProperty("version", out var value) && value.ValueKind == JsonValueKind.String &&
                    value.GetString() is { Length: > 0 and <= 40 } text) version = text;
            }
            var include = connection.Service == "radarr" ? "includeMovie=true" : "includeSeries=true";
            using var page = await Get(secret.Address, secret.Key,
                $"/api/v3/queue?page=1&pageSize={DeviceStore.ArrQueueLimit}&{include}", token);
            if (page != null && DeviceStore.ParseQueue(connection.Service, page.RootElement) is { } items)
            {
                store.ReplaceQueue(connection.Service, items, Now);
                reached = true;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            if (token.IsCancellationRequested) throw;
        }
        store.ArrChecked(connection.Service, reached, version, Now);
    }

    private async Task Send(DeviceStore store, CancellationToken token)
    {
        if (Now < relayPause) return;
        foreach (var job in store.ActivityJobs(Now))
        {
            if (store.SignedActivity(job, Now) is not { } json) continue;
            int status;
            try
            {
                using var body = new StringContent(json, Encoding.UTF8, "application/json");
                body.Headers.ContentType!.CharSet = null;
                using var response = await Relay.PostAsync("https://jellycloud-relay.jellycloud-player.workers.dev/v1/activity", body, token);
                status = (int)response.StatusCode;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                if (token.IsCancellationRequested) throw;
                status = 503;
            }
            // 410: token or grant can never deliver again. 404: the service does not know Live Activities (yet): try again
            // much later, the activity ends on the device by itself.
            store.ActivitySent(job, delivered: status == 202, gone: status is 410 or 403, Now);
            if (status is 404) { relayPause = Now + 3600; return; }
            if (status is 429 || status >= 500) { relayPause = Now + 120; return; }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                if (Plugin.Instance is not { Configuration: { EnableArr: true, EnableArrApi: true } config } plugin) continue;
                var store = plugin.Store();
                foreach (var connection in store.ArrConnections())
                    if (Now - connection.Checked >= Wait(connection.Failures)) await Poll(store, connection, token);
                if (config is { EnableActivities: true, EnablePush: true }) await Send(store, token);
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                // Category only: never an address, a key or a title.
                log.LogWarning("Jellycloud queue check paused ({Category})", e.GetType().Name);
            }
        }
    }
}
