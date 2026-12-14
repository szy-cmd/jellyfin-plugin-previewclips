using System.Net.Mime;
using Jellyfin.Plugin.PreviewClips.Core;
using Jellyfin.Plugin.PreviewClips.Services;
using Jellyfin.Plugin.PreviewClips.Tasks;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PreviewClips.Api;

/// <summary>API behind the plugin's Movies and Editor pages. Administrators only.</summary>
[ApiController]
[Route("PreviewClips")]
[Authorize(Policy = "RequiresElevation")]
public sealed class PreviewClipsController : ControllerBase
{
    private const int ScoreStep = 5;
    private readonly MovieLibrary _library;
    private readonly MovieStore _store;
    private readonly ClipService _clips;
    private readonly PreviewService _previews;
    private readonly ITaskManager _tasks;

    public PreviewClipsController(MovieLibrary library, MovieStore store, ClipService clips, PreviewService previews, ITaskManager tasks)
    {
        _library = library;
        _store = store;
        _clips = clips;
        _previews = previews;
        _tasks = tasks;
    }

    /// <summary>Movie libraries on the server, with the ones the plugin covers ticked.</summary>
    [HttpGet("Libraries")]
    public ActionResult<IReadOnlyList<LibraryInfo>> Libraries() => Ok(_library.Libraries());

    /// <summary>Every covered movie with its status and picked moments, plus the task's progress.</summary>
    [HttpGet("Movies")]
    public async Task<ActionResult<object>> Movies()
    {
        var list = new List<object>();
        foreach (var m in _library.CoveredMovies().OrderBy(x => x.SortName, StringComparer.CurrentCultureIgnoreCase))
        {
            var r = _store.Get(m.Id);
            var t = r is { Status: not ClipStatus.Attention } ? await _clips.TileDirectoryAsync(m).ConfigureAwait(false) : null;
            list.Add(new
            {
                Id = m.Id.ToString("N"),
                Title = m.Name,
                Year = m.ProductionYear,
                Runtime = (m.RunTimeTicks ?? 0) / 10_000_000,
                Status = r?.Status.ToString() ?? "New",
                r?.Reason,
                r?.Error,
                Segments = r?.Segments ?? [],
                Custom = r?.CustomSegments is not null,
                NeedsCheck = r?.NeedsCheck ?? false,
                ClipSizeMb = r?.ClipSizeMb,
                HasClip = r?.ClipPath is not null,
                Thumb = t is { } x ? new { x.Interval, x.TilesX, x.TilesY } : null,
            });
        }

        return Ok(new { Movies = list, Task = TaskState(), Current = CurrentRender(), Plugin.Instance!.Configuration.FirstBatchStarted, LibrariesChosen = Plugin.Instance.Configuration.LibraryIds.Length > 0 });
    }

    /// <summary>Just the task's state, for polling while it runs.</summary>
    [HttpGet("Status")]
    public ActionResult<object> Status()
    {
        var current = _store.All.FirstOrDefault(r => r.Status == ClipStatus.Rendering);
        return Ok(new
        {
            Task = TaskState(),
            Current = current?.Id.ToString("N"),
            Counts = _store.All.GroupBy(r => r.Status.ToString()).ToDictionary(g => g.Key, g => g.Count()),
        });
    }

    /// <summary>Renders every planned movie that isn't skipped. Afterwards new movies are handled automatically.</summary>
    [HttpPost("Start")]
    public ActionResult Start()
    {
        var config = Plugin.Instance!.Configuration;
        foreach (var r in _store.All.Where(r => r.Status is ClipStatus.Planned or ClipStatus.Failed))
        {
            r.Status = ClipStatus.Queued;
            _store.Save(r);
        }

        if (!config.FirstBatchStarted)
        {
            config.FirstBatchStarted = true;
            Plugin.Instance.SaveConfiguration();
        }

        _tasks.QueueScheduledTask<MakePreviewClipsTask>();
        return NoContent();
    }

    /// <summary>Stops the running batch. Movies not done yet stay queued for the next run.</summary>
    [HttpPost("Stop")]
    public ActionResult Stop()
    {
        _tasks.CancelIfRunning<MakePreviewClipsTask>();
        return NoContent();
    }

    /// <summary>Plans the covered movies now (no rendering until Start).</summary>
    [HttpPost("Scan")]
    public ActionResult Scan()
    {
        _tasks.QueueScheduledTask<MakePreviewClipsTask>();
        return NoContent();
    }

    /// <summary>Everything the editor needs for one movie.</summary>
    [HttpGet("Movies/{id}")]
    public async Task<ActionResult<object>> Movie([FromRoute] Guid id, CancellationToken ct)
    {
        if (_library.GetMovie(id) is not { } movie)
        {
            return NotFound();
        }

        var rec = _store.Get(id);
        var tiles = await _clips.TileDirectoryAsync(movie).ConfigureAwait(false);
        var signals = _store.LoadSignals(id);
        if (rec is null || tiles is null || signals is null || rec.AutoSegments.Count == 0)
        {
            return Ok(new { Id = id.ToString("N"), Title = movie.Name, Year = movie.ProductionYear, Ready = false, rec?.Reason });
        }

        var src = await _clips.SourceAsync(movie, ct).ConfigureAwait(false);
        var settings = Plugin.Instance!.Configuration.ToClipSettings();
        int seconds = (int)Math.Ceiling(signals.DurationSeconds);
        var parts = SegmentPlanner.ScoreComponents(signals, seconds);
        string clip = ClipService.TrailerPath(movie);
        return Ok(new
        {
            Id = id.ToString("N"),
            Ready = true,
            Title = movie.Name,
            Year = movie.ProductionYear,
            DurationSec = signals.DurationSeconds,
            Source = $"{src.Width}×{src.Height}" + (src.IsHdr ? " HDR" : string.Empty),
            Audio = new { Wanted = _clips.AudioPreference(movie), Track = src.AudioLanguage, src.AudioIsDefault },
            Status = rec.Status.ToString(),
            Thumb = new { Interval = tiles.Value.Interval, tiles.Value.TilesX, tiles.Value.TilesY, W = tiles.Value.Width, Count = signals.ThumbLuma.Length },
            Settings = new { ClipLength = settings.ClipLengthSeconds, Segments = settings.SegmentCount, MaxSegments = 8, SkipStart = settings.SkipStartSeconds, SpoilerPct = settings.SpoilerLimitPercent, MinGap = settings.MinGapSeconds, Height = Plugin.Instance.Configuration.OutputHeight },
            rec.CreditsStart,
            rec.IntroEnd,
            ScoreStep,
            Score = Downsample(SegmentPlanner.Combine(parts, seconds), ScoreStep),
            Components = parts.ToDictionary(p => p.Name, p => Downsample(p.Values, ScoreStep)),
            AutoSegments = rec.AutoSegments,
            CustomSegments = rec.CustomSegments,
            Mode = rec.Status == ClipStatus.Skipped ? "excluded" : rec.CustomSegments is null ? "auto" : "custom",
            rec.NeedsCheck,
            HasClip = System.IO.File.Exists(clip),
            rec.ClipSizeMb,
        });
    }

    /// <summary>One trickplay sheet (10×10 thumbnails).</summary>
    [HttpGet("Movies/{id}/Tile/{index:int}")]
    public async Task<ActionResult> Tile([FromRoute] Guid id, [FromRoute] int index)
    {
        if (_library.GetMovie(id) is not { } movie || await _clips.TileDirectoryAsync(movie).ConfigureAwait(false) is not { } t)
        {
            return NotFound();
        }

        var path = Path.Combine(t.Dir, $"{Math.Max(0, index)}.jpg");
        return System.IO.File.Exists(path) ? PhysicalFile(path, MediaTypeNames.Image.Jpeg) : NotFound();
    }

    /// <summary>A sharp frame from the movie itself.</summary>
    [HttpGet("Movies/{id}/Frame")]
    public async Task<ActionResult> Frame([FromRoute] Guid id, [FromQuery] double t, CancellationToken ct)
        => _library.GetMovie(id) is { } m ? File(await _previews.FrameAsync(m, Math.Max(0, t), ct).ConfigureAwait(false), MediaTypeNames.Image.Jpeg) : NotFound();

    /// <summary>A quick draft video of one moment, so it can be played before anything is rendered.</summary>
    [HttpGet("Movies/{id}/Moment")]
    public async Task<ActionResult> Moment([FromRoute] Guid id, [FromQuery] double start, [FromQuery] double length, CancellationToken ct)
        => _library.GetMovie(id) is { } m ? File(await _previews.MomentAsync(m, Math.Max(0, start), length, ct).ConfigureAwait(false), "video/mp4") : NotFound();

    /// <summary>The rendered clip.</summary>
    [HttpGet("Movies/{id}/Clip")]
    public ActionResult Clip([FromRoute] Guid id)
    {
        if (_library.GetMovie(id) is not { } movie)
        {
            return NotFound();
        }

        var path = ClipService.TrailerPath(movie);
        return System.IO.File.Exists(path) ? PhysicalFile(path, "video/mp4", enableRangeProcessing: true) : NotFound();
    }

    /// <summary>Saves the editor's choice: automatic moments, hand-picked moments, or no clip.</summary>
    [HttpPut("Movies/{id}/Override")]
    public ActionResult Override([FromRoute] Guid id, [FromBody] OverrideRequest body)
    {
        var rec = _store.Get(id);
        if (rec is null)
        {
            return NotFound();
        }

        switch (body.Mode)
        {
            case "excluded":
                rec.Status = ClipStatus.Skipped;
                break;
            case "custom" when body.Segments is { Count: > 0 }:
                rec.CustomSegments = body.Segments
                    .Select(s => new SegmentDto { Start = Math.Clamp(s.Start, 0, rec.DurationSeconds), Length = Math.Clamp(s.Length, 1, 30) })
                    .OrderBy(s => s.Start)
                    .Take(8)
                    .ToList();
                rec.NeedsCheck = false;
                if (rec.Status == ClipStatus.Skipped)
                {
                    rec.Status = ClipStatus.Planned;
                }

                break;
            default:
                rec.CustomSegments = null;
                rec.NeedsCheck = false;
                if (rec.Status == ClipStatus.Skipped)
                {
                    rec.Status = ClipStatus.Planned;
                }

                break;
        }

        if (rec.Status is ClipStatus.Done or ClipStatus.Planned && _library.GetMovie(id) is { } movie)
        {
            // Back to the moments the clip was made from means the clip is current again: no re-render.
            rec.Status = _clips.ClipIsCurrent(movie, rec) ? ClipStatus.Done : ClipStatus.Planned;
        }

        _store.Save(rec);
        return NoContent();
    }

    /// <summary>Skip (or un-skip) a movie from the Movies list.</summary>
    [HttpPost("Movies/{id}/Skip")]
    public async Task<ActionResult> Skip([FromRoute] Guid id, [FromQuery] bool skip = true, CancellationToken ct = default)
    {
        var result = Override(id, new OverrideRequest { Mode = skip ? "excluded" : (_store.Get(id)?.CustomSegments is null ? "auto" : "custom"), Segments = _store.Get(id)?.CustomSegments });

        // Skipped means no clip: also remove one this plugin made earlier (e.g. an out-of-date one).
        if (skip && result is NoContentResult && _library.GetMovie(id) is { } movie && _store.Get(id) is { } rec && rec.ClipPath is not null)
        {
            await _clips.RemoveClipAsync(movie, rec, ct).ConfigureAwait(false);
            _store.Save(rec);
        }

        return result;
    }

    /// <summary>
    /// Clips made with older output settings (resolution, quality, ...). With <paramref name="dryRun"/> only counts them;
    /// otherwise queues them and starts rendering. The old clip keeps playing until its replacement is ready.
    /// </summary>
    [HttpPost("Remake")]
    public async Task<ActionResult> Remake([FromQuery] bool dryRun = false, CancellationToken ct = default)
    {
        int count = 0;
        foreach (var movie in _library.CoveredMovies())
        {
            if (_store.Get(movie.Id) is not { } rec || rec.ClipPath is null || rec.Status is not (ClipStatus.Done or ClipStatus.Planned))
            {
                continue;
            }

            // Probe (cached) so a changed audio language counts too.
            try
            {
                await _clips.SourceAsync(movie, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
            }

            if (_clips.ClipIsCurrent(movie, rec))
            {
                continue;
            }

            count++;
            if (!dryRun)
            {
                rec.Status = ClipStatus.Queued;
                _store.Save(rec);
            }
        }

        if (!dryRun && count > 0)
        {
            _tasks.QueueScheduledTask<MakePreviewClipsTask>();
        }

        return Ok(new { Count = count });
    }

    /// <summary>Picks the moments again from scratch.</summary>
    [HttpPost("Movies/{id}/Repick")]
    public async Task<ActionResult> Repick([FromRoute] Guid id, CancellationToken ct)
    {
        if (_library.GetMovie(id) is not { } movie)
        {
            return NotFound();
        }

        var rec = await _clips.PlanAsync(movie, true, ct).ConfigureAwait(false);
        return Ok(rec.AutoSegments);
    }

    /// <summary>Queues this movie for rendering and starts the task.</summary>
    [HttpPost("Movies/{id}/Render")]
    public ActionResult Render([FromRoute] Guid id)
    {
        var rec = _store.Get(id);
        if (rec is null || rec.Status == ClipStatus.Attention)
        {
            return BadRequest(rec?.Reason ?? "This movie hasn't been analysed yet.");
        }

        rec.Status = ClipStatus.Queued;
        _store.Save(rec);
        _tasks.QueueScheduledTask<MakePreviewClipsTask>();
        return NoContent();
    }

    /// <summary>Where this movie's render stands, for the editor's progress view.</summary>
    [HttpGet("Movies/{id}/RenderState")]
    public ActionResult<object> RenderState([FromRoute] Guid id)
    {
        if (_store.Get(id) is not { } rec)
        {
            return NotFound();
        }

        var config = Plugin.Instance!.Configuration;
        var cur = RenderProgress.Current;
        bool mine = cur?.Id == id;
        int ahead = rec.Status == ClipStatus.Queued ? _store.All.Count(r => r.Id != id && r.Status is ClipStatus.Queued or ClipStatus.Rendering) : 0;
        double? elapsed = mine && RenderProgress.StartedUtc is { } t0 ? (DateTime.UtcNow - t0).TotalSeconds : null;
        return Ok(new
        {
            Status = rec.Status.ToString(),
            Progress = mine ? cur!.Value.Fraction : (double?)null,
            Phase = mine ? RenderProgress.Phase : null,
            ElapsedSec = elapsed,
            Ahead = ahead,
            Task = TaskState(),
            rec.Error,
            rec.ClipSizeMb,
            RenderedTicks = rec.RenderedUtc?.Ticks,
            Settings = new { Height = config.OutputHeight, Quality = config.Quality.ToString(), Gpu = _clips.UseGpu, Crop = config.CropBlackBars, Cropped = mine && _clips.LastCrop },
        });
    }

    /// <summary>
    /// Deletes every clip this plugin made (only files carrying its tag). With <paramref name="dryRun"/> only counts them.
    /// Automatic clips stay off until Start is pressed again, so nothing is re-made behind the user's back.
    /// </summary>
    [HttpPost("DeleteAll")]
    public async Task<ActionResult<object>> DeleteAll([FromQuery] bool dryRun = false, CancellationToken ct = default)
    {
        var withClip = _store.All.Where(r => r.ClipPath is not null).ToList();
        if (dryRun)
        {
            return Ok(new { Count = withClip.Count, SizeMb = Math.Round(withClip.Sum(r => r.ClipSizeMb ?? 0)) });
        }

        _tasks.CancelIfRunning<MakePreviewClipsTask>();
        var config = Plugin.Instance!.Configuration;
        config.FirstBatchStarted = false;
        Plugin.Instance.SaveConfiguration();

        int deleted = 0;
        foreach (var rec in _store.All)
        {
            if (_library.GetMovie(rec.Id) is { } movie && rec.ClipPath is not null && await _clips.RemoveClipAsync(movie, rec, ct).ConfigureAwait(false))
            {
                deleted++;
            }

            if (rec.Status is ClipStatus.Done or ClipStatus.Queued or ClipStatus.Rendering or ClipStatus.Failed)
            {
                rec.Status = ClipStatus.Planned;
                _store.Save(rec);
            }
        }

        return Ok(new { Deleted = deleted });
    }

    /// <summary>Deletes this movie's clip (only if the plugin made it).</summary>
    [HttpDelete("Movies/{id}/Clip")]
    public async Task<ActionResult> DeleteClip([FromRoute] Guid id, CancellationToken ct)
    {
        if (_library.GetMovie(id) is not { } movie || _store.Get(id) is not { } rec)
        {
            return NotFound();
        }

        await _clips.RemoveClipAsync(movie, rec, ct).ConfigureAwait(false);
        rec.Status = rec.Status == ClipStatus.Skipped ? ClipStatus.Skipped : ClipStatus.Planned;
        _store.Save(rec);
        return NoContent();
    }

    private static object? CurrentRender()
        => RenderProgress.Current is { } c ? new { Id = c.Id.ToString("N"), Progress = c.Fraction } : null;

    private object TaskState()
    {
        var worker = _tasks.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask is MakePreviewClipsTask);
        return new { State = worker?.State.ToString() ?? "Idle", Progress = worker?.CurrentProgress };
    }

    private static float[] Downsample(float[] v, int step)
    {
        var o = new float[(v.Length + step - 1) / step];
        for (int i = 0; i < o.Length; i++)
        {
            float sum = 0;
            int n = 0;
            for (int j = i * step; j < Math.Min(v.Length, (i + 1) * step); j++, n++)
            {
                sum += v[j];
            }

            o[i] = n > 0 ? MathF.Round(sum / n, 3) : 0;
        }

        return o;
    }
}

/// <summary>Body of <c>PUT /PreviewClips/Movies/{id}/Override</c>.</summary>
public sealed class OverrideRequest
{
    /// <summary><c>auto</c>, <c>custom</c> or <c>excluded</c>.</summary>
    public string Mode { get; set; } = "auto";

    public List<SegmentDto>? Segments { get; set; }
}
