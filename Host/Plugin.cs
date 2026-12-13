// SPDX-License-Identifier: GPL-3.0-only
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Jellycloud.Host;

public sealed class Configuration : BasePluginConfiguration
{
    public bool EnableDiscovery { get; set; } = true;
    public bool EnablePush { get; set; }
    public bool EnableLibrary { get; set; }
    public bool EnableSeerr { get; set; }
    public string WebhookHash { get; set; } = "";
    /// 0.6, set by the plugin itself: the last Seerr webhook for a series named its seasons (template with "{{extra}}").
    /// Only then the feature "firstEpisodesPush" is offered.
    public bool SeerrSeasons { get; set; }
    public bool EnablePairing { get; set; }
    public bool EnableSettings { get; set; }
    public bool EnableStatistics { get; set; }
    public bool EnableArr { get; set; }
    public string ArrHash { get; set; } = "";
    /// 0.6: read the queue of Radarr and Sonarr with a stored API key. Needs `EnableArr`.
    public bool EnableArrApi { get; set; }
    /// 0.6: pass the progress on to Live Activities of paired devices. Needs `EnableArrApi` and `EnablePush`.
    public bool EnableActivities { get; set; }
    public int StatisticsRetentionDays { get; set; } = 90;
}

public sealed class Plugin : BasePlugin<Configuration>, IHasWebPages
{
    private readonly object gate = new();
    private Installation? installation;

    public Plugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer)
    {
        Instance = this;
    }

    internal static Plugin? Instance { get; private set; }
    public override string Name => "Jellycloud";
    public override Guid Id => new("7af1c395-b439-4982-825c-c2afab792496");
    public override string Description => "Optionale Verbindung zum Jellycloud Player";

    internal Installation GetInstallation()
    {
        // Jellyfin assigns DataFolderPath after constructing the plugin.
        lock (gate)
        {
            return installation ??= Installation.Open(DataFolderPath);
        }
    }

    internal DeviceStore Store() => new(DataFolderPath, GetInstallation());

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo { Name = Name, EmbeddedResourcePath = "Jellyfin.Plugin.Jellycloud.Host.dashboard.html" };
        yield return new PluginPageInfo { Name = "Jellycloud.js", EmbeddedResourcePath = "Jellyfin.Plugin.Jellycloud.Host.dashboard.js" };
    }
}
