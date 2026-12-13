using System.Globalization;
using Jellyfin.Plugin.PreviewClips.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.PreviewClips;

/// <summary>
/// Preview Clips: builds short local trailers from the movies already in the library.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Plugin id. Never change this: Jellyfin keys settings and updates on it.</summary>
    public static readonly Guid PluginId = Guid.Parse("dbf81048-4d10-43f7-b164-f7dbd0718f30");

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Preview Clips";

    public override Guid Id => PluginId;

    public override string Description =>
        "Makes short preview clips (local trailers) from your own movies, for the Media Bar and anything else that plays local trailers.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        var ns = GetType().Namespace;
        PluginPageInfo Page(string name, string file, string? title = null) => new()
        {
            Name = name,
            DisplayName = title,

            // The Settings page gets its own entry under Plugins in the dashboard sidebar.
            EnableInMainMenu = title is not null,
            MenuIcon = title is not null ? "movie_filter" : null,
            EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Web.{1}", ns, file),
        };

        return
        [
            Page("PreviewClips", "configPage.html", "Preview Clips"),
            Page("PreviewClipsJs", "configPage.js"),
            Page("PreviewClipsMovies", "movies.html"),
            Page("PreviewClipsMoviesJs", "movies.js"),
            Page("PreviewClipsEditor", "editor.html"),
            Page("PreviewClipsEditorJs", "editor.js"),
        ];
    }
}
