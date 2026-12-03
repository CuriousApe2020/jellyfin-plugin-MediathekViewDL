using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.MediathekViewDL.Api;
using Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services;
using Jellyfin.Plugin.MediathekViewDL.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MediathekViewDL;

/// <summary>
/// The main plugin class.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Instance of the <see cref="IApplicationPaths"/> interface.</param>
    /// <param name="xmlSerializer">Instance of the <see cref="IXmlSerializer"/> interface.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Occurs whenever the plugin configuration was updated, regardless of whether
    /// the update came from Jellyfin's configuration endpoints or from plugin internals.
    /// </summary>
    public static event EventHandler? ConfigurationSaved;

    /// <inheritdoc />
    public override string Name => "CuriousApes-MediathekView-Downloader";

    /// <inheritdoc />
    public override string Description => "Sucht und lädt Inhalte aus den Mediatheken über die MediathekViewWeb-API. Community-Fork von CatNoir2006/jellyfin-plugin-MediathekViewDL mit zusätzlichen Funktionen.";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("b24a1e41-befb-455c-8417-69b89f25c335");

    /// <summary>
    /// Gets the static plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>
    /// Gets the exception that occurred during plugin initialization, if any.
    /// </summary>
    public Exception? InitializationException { get; internal set; }

    /// <summary>
    /// Notifies all <see cref="ConfigurationSaved"/> subscribers that the plugin configuration was updated.
    /// </summary>
    internal static void RaiseConfigurationSaved()
    {
        ConfigurationSaved?.Invoke(null, EventArgs.Empty);
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        // VUE.JS PluginPage
        yield return
            new PluginPageInfo() { Name = Name + "VueJS", EnableInMainMenu = true, EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.Web.configPageVueJS.html", GetType().Namespace) };

        yield return
            new PluginPageInfo { Name = "MediathekViewDLForkVueJS.js", EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.Web.MediathekViewDLForkVueJS.js", GetType().Namespace) };
    }
}
