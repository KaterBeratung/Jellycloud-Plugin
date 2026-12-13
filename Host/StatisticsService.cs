// SPDX-License-Identifier: GPL-3.0-only
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellycloud.Host;

internal sealed class StatisticsService(ISessionManager sessions, ILogger<StatisticsService> log) : IHostedService
{
    private readonly PlayClock clock = new();
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static bool Enabled => Plugin.Instance?.Configuration.EnableStatistics == true;
    private static string? Key(PlaybackProgressEventArgs e) =>
        e.Session?.Id is { Length: > 0 } session && e.Item is Movie or Episode ? session + ":" + e.Item!.Id.ToString("N") : null;

    private void Progress(object? sender, PlaybackProgressEventArgs e)
    {
        if (Enabled && Key(e) is { } key) clock.Report(key, e.IsPaused, Now, Method(e));
    }

    private static string Method(PlaybackProgressEventArgs e)
    {
        var transcoding = e.Session?.TranscodingInfo;
        return DeviceStore.Method(e.Session?.PlayState?.PlayMethod?.ToString(), transcoding?.IsVideoDirect, transcoding?.IsAudioDirect);
    }

    private void Stopped(object? sender, PlaybackStopEventArgs e)
    {
        if (Key(e) is not { } key) return;
        var seconds = clock.Stop(key, Now, out var method);
        clock.Forget(Now - 6 * 3600);
        if (!Enabled || seconds < 30 || Plugin.Instance is not { } plugin) return;
        try
        {
            var store = plugin.Store();
            // The store records only for accounts that consented.
            // Title, device and method are kept only for accounts that agreed to the detail as well.
            var episode = e.Item as Episode;
            var detail = new PlayDetail(e.Item!.Id, e.Item.Name ?? "", episode?.SeriesName, episode?.ParentIndexNumber,
                episode?.IndexNumber, e.DeviceName ?? e.Session?.DeviceName ?? "", e.ClientName ?? e.Session?.Client ?? "",
                DeviceStore.Worse(method, Method(e)));
            foreach (var user in e.Users) store.Record(user.Id, e.Item is Movie ? "movie" : "episode", seconds, Now, detail);
        }
        catch (Exception error) { log.LogWarning("Jellycloud statistics were not stored: {Type}", error.GetType().Name); }
    }

    public Task StartAsync(CancellationToken token)
    {
        sessions.PlaybackStart += Progress;
        sessions.PlaybackProgress += Progress;
        sessions.PlaybackStopped += Stopped;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken token)
    {
        sessions.PlaybackStart -= Progress;
        sessions.PlaybackProgress -= Progress;
        sessions.PlaybackStopped -= Stopped;
        return Task.CompletedTask;
    }
}
