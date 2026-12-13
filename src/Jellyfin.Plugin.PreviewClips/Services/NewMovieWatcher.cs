using Jellyfin.Plugin.PreviewClips.Tasks;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>
/// After the first Start, runs the task a couple of minutes after new movies arrive, so they get clips
/// without waiting for the nightly run. Several additions in a row lead to one run.
/// </summary>
public sealed class NewMovieWatcher : IHostedService, IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(2);
    private readonly ILibraryManager _library;
    private readonly ITaskManager _tasks;
    private Timer? _timer;

    public NewMovieWatcher(ILibraryManager library, ITaskManager tasks)
    {
        _library = library;
        _tasks = tasks;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnItemAdded;
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var config = Plugin.Instance?.Configuration;
        if (e.Item is not Movie || config is null || !config.FirstBatchStarted || !config.AutoRenderNew || config.LibraryIds.Length == 0)
        {
            return;
        }

        _timer ??= new Timer(_ => _tasks.QueueScheduledTask<MakePreviewClipsTask>());
        _timer.Change(Delay, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => _timer?.Dispose();
}
