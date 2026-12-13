using Jellyfin.Plugin.PreviewClips.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PreviewClips.Tasks;

/// <summary>
/// The plugin's main job (Dashboard → Scheduled Tasks → "Make preview clips"):
/// 1. plans every movie in the ticked libraries (≈5 s per new movie, instant when nothing changed);
/// 2. renders what is queued, plus, after the first Start, any movie whose clip is missing or out of date.
/// </summary>
public sealed class MakePreviewClipsTask : IScheduledTask
{
    private readonly MovieLibrary _library;
    private readonly ClipService _clips;
    private readonly MovieStore _store;
    private readonly ILogger<MakePreviewClipsTask> _log;

    public MakePreviewClipsTask(MovieLibrary library, ClipService clips, MovieStore store, ILogger<MakePreviewClipsTask> log)
    {
        _library = library;
        _clips = clips;
        _store = store;
        _log = log;
    }

    public string Name => "Make preview clips";

    public string Key => "PreviewClipsMake";

    public string Description => "Picks the liveliest spoiler-safe moments of each movie in the chosen libraries and renders them into a short local trailer.";

    public string Category => "Preview Clips";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks },
    ];

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance!.Configuration;
        var movies = _library.CoveredMovies();
        var covered = movies.Select(m => m.Id).ToHashSet();

        // Movies that left the covered libraries or were deleted: drop the record, delete our clip if the movie is gone.
        foreach (var rec in _store.All.Where(r => !covered.Contains(r.Id)))
        {
            await _clips.CleanUpOrphanAsync(rec, cancellationToken).ConfigureAwait(false);
        }

        // 1. Plan (first 25 % of the progress bar).
        for (int i = 0; i < movies.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _clips.PlanAsync(movies[i], false, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Could not plan {Movie}", movies[i].Name);
                var rec = _store.Get(movies[i].Id) ?? new MovieRecord { Id = movies[i].Id, Path = movies[i].Path };
                rec.Status = ClipStatus.Attention;
                rec.Reason = "Couldn't analyse this file: " + ex.Message;
                _store.Save(rec);
            }

            progress.Report(25.0 * (i + 1) / Math.Max(1, movies.Count));
        }

        // 2. Render: everything queued, and after the first Start also anything planned but without a current clip.
        bool auto = config.FirstBatchStarted && config.AutoRenderNew;
        var byId = movies.ToDictionary(m => m.Id);
        bool Wanted(MovieRecord? r) => r is not null && (r.Status == ClipStatus.Queued || (auto && r.Status is ClipStatus.Planned or ClipStatus.Failed));
        var work = movies.Select(m => _store.Get(m.Id)).Where(Wanted).Select(r => r!.Id).ToList();
        var seen = new HashSet<Guid>(work);

        for (int i = 0; i < work.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Read it fresh: it may have been skipped or edited since the batch started.
            var rec = _store.Get(work[i]);
            if (rec is null || !Wanted(rec) || !byId.TryGetValue(work[i], out var movie))
            {
                continue;
            }

            rec.Status = ClipStatus.Rendering;
            _store.Save(rec);
            int index = i;
            var movieProgress = new Progress<double>(f =>
            {
                RenderProgress.Set(rec.Id, f);
                progress.Report(25 + (75.0 * (index + f) / work.Count));
            });
            RenderProgress.Set(rec.Id, 0);
            try
            {
                await _clips.RenderAsync(movie, rec, cancellationToken, movieProgress).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                rec.Status = ClipStatus.Queued;
                _store.Save(rec);
                throw;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Rendering the preview clip for {Movie} failed", movie.Name);
                rec.Status = ClipStatus.Failed;
                rec.Error = ex.Message;
                _store.Save(rec);
            }

            finally
            {
                RenderProgress.Clear();
            }

            progress.Report(25 + (75.0 * (i + 1) / work.Count));

            // Movies queued while this batch ran (Save & render, Start) are done in the same run.
            if (i == work.Count - 1)
            {
                foreach (var m in movies)
                {
                    if (!seen.Contains(m.Id) && _store.Get(m.Id)?.Status == ClipStatus.Queued)
                    {
                        seen.Add(m.Id);
                        work.Add(m.Id);
                    }
                }
            }
        }

        progress.Report(100);
    }
}
