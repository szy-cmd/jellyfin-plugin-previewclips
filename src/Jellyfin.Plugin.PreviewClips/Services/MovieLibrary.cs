using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>A movie library the user can tick in Settings.</summary>
public sealed record LibraryInfo(string Id, string Name, bool Selected);

/// <summary>Finds the movies the plugin covers: only those in the libraries ticked in Settings.</summary>
public sealed class MovieLibrary
{
    private readonly ILibraryManager _library;

    public MovieLibrary(ILibraryManager library) => _library = library;

    /// <summary>All movie libraries on the server.</summary>
    public IReadOnlyList<LibraryInfo> Libraries()
    {
        var selected = new HashSet<string>(Plugin.Instance!.Configuration.LibraryIds, StringComparer.OrdinalIgnoreCase);
        return _library.GetVirtualFolders()
            .Where(f => string.Equals(f.CollectionType?.ToString(), "movies", StringComparison.OrdinalIgnoreCase))
            .Select(f => new LibraryInfo(f.ItemId, f.Name, selected.Contains(f.ItemId)))
            .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Movies in the ticked libraries. Nothing is covered until a library is ticked.</summary>
    public IReadOnlyList<Movie> CoveredMovies()
    {
        var ids = Plugin.Instance!.Configuration.LibraryIds
            .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        return _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            AncestorIds = ids,
            Recursive = true,
            IsVirtualItem = false,
        })
            .OfType<Movie>()
            .Where(m => !string.IsNullOrEmpty(m.Path))
            .ToList();
    }

    public Movie? GetMovie(Guid id) => _library.GetItemById(id) as Movie;
}
