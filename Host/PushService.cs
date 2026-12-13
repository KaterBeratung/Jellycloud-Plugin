// SPDX-License-Identifier: GPL-3.0-only
using Jellyfin.Data;
using System.Net;
using System.Text;
using System.Threading.Channels;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Jellyfin.Database.Implementations.Enums;

namespace Jellyfin.Plugin.Jellycloud.Host;

public sealed class RegisterPush : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        services.AddHostedService<PushService>();
        services.AddHostedService<StatisticsService>();
        services.AddHostedService<ArrService>();
    }
}

internal sealed class PushService(ILibraryManager library, IUserManager users, ILogger<PushService> log) : BackgroundService
{
    private readonly Channel<Guid> additions = Channel.CreateBounded<Guid>(512);
    private static readonly HttpClient Relay = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(18) };
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static long pause, lastStatus, lastAt;
    internal static long PauseUntil => Interlocked.Read(ref pause);
    internal static long LastStatus => Interlocked.Read(ref lastStatus);
    internal static long LastAt => Interlocked.Read(ref lastAt);
    private long pauseUntil { get => Interlocked.Read(ref pause); set => Interlocked.Exchange(ref pause, value); }
    private long nextPrune;
    private void Added(object? sender, ItemChangeEventArgs e)
    {
        // Library messages need EnableLibrary; first episodes of a requested series need the Seerr webhook instead.
        if (Plugin.Instance?.Configuration is not { EnablePush: true } cfg || !(cfg.EnableLibrary
            ? e.Item is Movie or Episode or Series : cfg is { EnableSeerr: true, SeerrSeasons: true } && e.Item is Episode)) return;
        additions.Writer.TryWrite(e.Item.Id);
    }

    /// Seerr has no event for "some episodes are there" (its `Notification` enum ends with MEDIA_AVAILABLE for the whole
    /// request). The event that does exist is Jellyfin's own: an episode file arrived. It is told to the account that asked for
    /// that season through Seerr, once per request, and only if that account may see the episode. The message waits ten
    /// minutes: Seerr scans Jellyfin every five by default, and if it reports the whole request as available meanwhile,
    /// `CloseRequest` drops the waiting message, so nobody gets "first episodes" and "available" for the same arrival.
    /// False: Jellyfin does not know the season or the TMDB number of the series yet (a new series gets them while its
    /// metadata is fetched, after the item was added); the caller asks again later.
    private bool FirstEpisodes(Plugin plugin, DeviceStore store, Episode episode)
    {
        if (plugin.Configuration is not { EnableSeerr: true, SeerrSeasons: true, WebhookHash.Length: 64 }) return true;
        if (episode.ParentIndexNumber is not int season || episode.Series is not { } series ||
            !int.TryParse(MediaBrowser.Model.Entities.ProviderIdsExtensions.GetProviderId(series, MediaBrowser.Model.Entities.MetadataProvider.Tmdb), out var tmdb) || tmdb <= 0) return false;
        var owners = store.FirstEpisodes(tmdb, season, Now, owner => users.GetUserById(owner) is { } user &&
            !user.HasPermission(PermissionKind.IsDisabled) && episode.IsVisible(user));
        foreach (var owner in owners)
            store.Enqueue(owner, null, "partial", $"partial:{tmdb}:{Now / 86400}", media: "tv", tmdb: tmdb, delay: 600);
        return true;
    }

    // Episodes whose series had no TMDB number yet: asked again once a minute, ten times, at most 200 at a time.
    private readonly Queue<(Guid Id, long Due, int Tries)> unresolved = new();
    private void Retry(Plugin plugin, DeviceStore store)
    {
        for (int i = unresolved.Count; i > 0; i--)
        {
            var entry = unresolved.Dequeue();
            if (entry.Due > Now) { unresolved.Enqueue(entry); continue; }
            if (library.GetItemById(entry.Id) is Episode episode && !FirstEpisodes(plugin, store, episode) && entry.Tries < 10)
                unresolved.Enqueue((entry.Id, Now + 60, entry.Tries + 1));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        library.ItemAdded += Added;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    if (Plugin.Instance is not { } plugin) continue;
                    var store = plugin.Store();
                    if (Now >= nextPrune)
                    {
                        store.Prune();
                        // A deleted Jellyfin account must not leave bindings, grants or settings behind.
                        foreach (var owner in store.Owners())
                            if (users.GetUserById(owner) == null) store.Forget(owner);
                        store.PruneStatistics(plugin.Configuration.StatisticsRetentionDays, Now);
                        store.PruneArr(Now);
                        nextPrune = Now + 3600;
                    }
                    if (!plugin.Configuration.EnablePush) continue;
                    Retry(plugin, store);
                    for (int i = 0; i < 50 && additions.Reader.TryRead(out var id); i++)
                    {
                        var item = library.GetItemById(id);
                        var kind = item switch { Movie => "movie", Series => "series", Episode => "episode", _ => null };
                        if (kind == null || item == null || item.LocationType == MediaBrowser.Model.Entities.LocationType.Virtual) continue;
                        if (item is Episode first && !FirstEpisodes(plugin, store, first) && unresolved.Count < 200)
                            unresolved.Enqueue((id, Now + 60, 1));
                        if (!plugin.Configuration.EnableLibrary) continue;
                        var source = item is Episode ep ? $"episode:{ep.SeriesId:N}:{Now / 120}" : $"{kind}:{id:N}";
                        store.Enqueue(null, null, kind, source, id, delay: kind == "episode" ? 120 : 25);
                    }
                    if (Now < pauseUntil) continue;
                    foreach (var job in store.Jobs())
                    {
                        if (!plugin.Configuration.EnablePush || Now < pauseUntil) break;
                        var user = users.GetUserById(job.Owner);
                        if (user == null || user.HasPermission(PermissionKind.IsDisabled) ||
                            (job.ItemId is Guid itemId && (!plugin.Configuration.EnableLibrary ||
                            library.GetItemById(itemId)?.IsVisible(user) != true)) ||
                            (job.MediaType != null && !plugin.Configuration.EnableSeerr))
                        {
                            store.Complete(job, "blocked");
                            continue;
                        }
                        var json = store.Signed(job);
                        if (json == null) continue;
                        int status;
                        try
                        {
                            using var body = new StringContent(json, Encoding.UTF8, "application/json");
                            body.Headers.ContentType!.CharSet = null;
                            using var response = await Relay.PostAsync("https://jellycloud-relay.jellycloud-player.workers.dev/v1/send", body, token);
                            status = (int)response.StatusCode;
                        }
                        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                        { status = 503; }
                        Interlocked.Exchange(ref lastStatus, status);
                        Interlocked.Exchange(ref lastAt, Now);
                        if (status == 202) store.Complete(job, "accepted");
                        else if (status == 410)
                        {
                            // Grant expired or the device registration is gone: nothing queued for it can arrive any more.
                            store.Complete(job, "expired");
                            store.Expire(job.Binding);
                        }
                        else if (status is 429 or 408 or 404 || status >= 500)
                        {
                            var wait = Math.Min(3600, 65 << Math.Min(5, job.Attempts)) + Random.Shared.Next(20);
                            if (status is 429 or 404) pauseUntil = Now + wait;
                            store.Complete(job, job.Attempts >= 6 ? "failed" : "queued", wait);
                        }
                        else store.Complete(job, "rejected");
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    log.LogWarning("Jellycloud delivery paused ({Category})", ex.GetType().Name);
                    pauseUntil = Now + 60;
                }
            }
        }
        finally { library.ItemAdded -= Added; }
    }
}
