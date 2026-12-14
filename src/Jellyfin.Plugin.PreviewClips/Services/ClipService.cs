using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.PreviewClips.Configuration;
using Jellyfin.Plugin.PreviewClips.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>
/// Plans and renders preview clips for single movies. Never touches a file it did not make:
/// clips carry a <c>PreviewClips:</c> tag in their metadata and only tagged files are replaced or deleted.
/// </summary>
public sealed class ClipService
{
    private readonly MovieStore _store;
    private readonly ITrickplayManager _trickplay;
    private readonly IKeyframeManager _keyframes;
    private readonly IMediaSegmentManager _segments;
    private readonly IChapterManager _chapters;
    private readonly ILibraryManager _library;
    private readonly ILibraryMonitor _monitor;
    private readonly IFileSystem _fileSystem;
    private readonly IMediaEncoder _encoder;
    private readonly ILogger<ClipService> _log;
    private readonly IServerConfigurationManager _serverConfig;
    private volatile bool _gpuFailed;
    private readonly ConcurrentDictionary<Guid, (string Dir, int TilesX, int TilesY, int Width, double Interval)> _tileDirs = new();
    private readonly ConcurrentDictionary<Guid, SourceInfo> _sources = new();

    private readonly ConcurrentDictionary<Guid, string> _sourceLang = new();

    /// <summary>
    /// Wanted audio languages for this movie, best first ("jpn,eng"). Setting "orig" = the film's original language from
    /// Jellyfin's metadata, then English; a language code = that one; "" = the file's default track.
    /// </summary>
    public string AudioPreference(Movie movie)
    {
        string set = Config.ClipAudioLanguage ?? string.Empty;
        if (set != "orig")
        {
            return set;
        }

        var orig = OriginalLanguage.Guess(movie.OriginalTitle, movie.ProductionLocations, movie.Name);
        return orig is null || orig == "eng" ? "eng" : orig + ",eng";
    }

    public ClipService(
        MovieStore store,
        ITrickplayManager trickplay,
        IKeyframeManager keyframes,
        IMediaSegmentManager segments,
        IChapterManager chapters,
        ILibraryManager library,
        ILibraryMonitor monitor,
        IFileSystem fileSystem,
        IMediaEncoder encoder,
        IServerConfigurationManager serverConfig,
        ILogger<ClipService> log)
    {
        _serverConfig = serverConfig;
        _store = store;
        _trickplay = trickplay;
        _keyframes = keyframes;
        _segments = segments;
        _chapters = chapters;
        _library = library;
        _monitor = monitor;
        _fileSystem = fileSystem;
        _encoder = encoder;
        _log = log;
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    private SignalExtractor Extractor => new(_encoder.EncoderPath, _encoder.ProbePath);

    /// <summary><c>&lt;movie file name&gt;-trailer.mp4</c> next to the movie: Jellyfin attaches it as a local trailer.</summary>
    public static string TrailerPath(Movie movie)
        => Path.Combine(Path.GetDirectoryName(movie.Path)!, Path.GetFileNameWithoutExtension(movie.Path) + "-trailer.mp4");

    // ------------------------------------------------------------------ planning

    /// <summary>Picks the moments for a movie. Cheap when nothing changed (cached signals, same settings).</summary>
    public async Task<MovieRecord> PlanAsync(Movie movie, bool force, CancellationToken ct)
    {
        var rec = _store.Get(movie.Id) ?? new MovieRecord { Id = movie.Id };
        var file = new FileInfo(movie.Path);
        rec.Path = movie.Path;
        if (!file.Exists)
        {
            return Attention(rec, "The movie file can't be found.");
        }

        bool sourceChanged = rec.SourceSize != 0 && (rec.SourceSize != file.Length || rec.SourceModifiedUtc != file.LastWriteTimeUtc);
        var settings = Config.ToClipSettings();
        string planKey = PlanKey(settings);

        if (movie.IsInMixedFolder)
        {
            return Attention(rec, "Shares a folder with other movies, so Jellyfin ignores trailers for it. Give it a folder of its own to get a clip.");
        }

        if (Config.ExistingTrailers == ExistingTrailerMode.SkipMovie && await HasForeignTrailerAsync(movie, ct).ConfigureAwait(false))
        {
            return Attention(rec, "Already has a trailer of its own, which is kept. (Settings: Existing trailers.)");
        }

        var tiles = await TileDirectoryAsync(movie).ConfigureAwait(false);
        if (tiles is null)
        {
            return Attention(rec, "No trickplay images yet. Turn on trickplay for this library or wait for Jellyfin to make them.");
        }

        bool upToDate = !force && !sourceChanged && rec.PlanKey == planKey && rec.AutoSegments.Count > 0 && rec.Status != ClipStatus.Attention;
        if (upToDate)
        {
            // Output settings (resolution, quality, ...) may have changed: a clip made with the old ones is out of date.
            if (rec.Status is ClipStatus.Done or ClipStatus.Planned)
            {
                await SourceAsync(movie, ct).ConfigureAwait(false);   // cached; tells which audio track a clip should use
                var now = ClipIsCurrent(movie, rec) ? ClipStatus.Done : ClipStatus.Planned;
                if (now != rec.Status)
                {
                    rec.Status = now;
                    _store.Save(rec);
                }
            }

            return rec;
        }

        var source = await SourceAsync(movie, ct).ConfigureAwait(false);
        var signals = (sourceChanged ? null : _store.LoadSignals(movie.Id)) ?? await ExtractSignalsAsync(movie, source, tiles.Value, ct).ConfigureAwait(false);
        var exclusions = await ExclusionsAsync(movie, source.DurationSeconds).ConfigureAwait(false);

        // Pace first (trickplay + keyframes), then sound for the ~18 finalist moments only.
        var windows = SegmentPlanner.CandidateWindows(signals, settings, exclusions);
        Dictionary<double, float>? sound = null;
        if (windows.Count > 1 && source.AudioStreamIndex >= 0)
        {
            var levels = await Extractor.MeasureWindowLoudnessAsync(source, windows, ct).ConfigureAwait(false);
            sound = windows.Select((w, i) => (w.Start, levels[i])).ToDictionary(x => x.Start, x => x.Item2);
        }

        var plan = SegmentPlanner.Plan(signals, settings, exclusions, sound);
        rec.AutoSegments = plan.Segments.Select(s => new SegmentDto { Start = s.Start, Length = s.Length, Score = s.Score }).ToList();
        rec.DurationSeconds = source.DurationSeconds;
        rec.IntroEnd = exclusions.IntroEnd;
        rec.CreditsStart = exclusions.CreditsStart;
        rec.SourceSize = file.Length;
        rec.SourceModifiedUtc = file.LastWriteTimeUtc;
        rec.PlanKey = planKey;
        rec.Reason = null;
        if (sourceChanged && rec.CustomSegments is not null)
        {
            rec.NeedsCheck = true;
        }

        rec.Status = rec.Status switch
        {
            ClipStatus.Skipped => ClipStatus.Skipped,
            ClipStatus.Queued => ClipStatus.Queued,
            _ when ClipIsCurrent(movie, rec) => ClipStatus.Done,
            _ => ClipStatus.Planned,
        };
        _store.Save(rec);
        _log.LogInformation("Planned {Movie}: {Moments}", movie.Name, string.Join(", ", rec.AutoSegments.Select(s => TimeSpan.FromSeconds(s.Start).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture))));
        return rec;
    }

    /// <summary>Whether the clip on disk matches the current moments and settings.</summary>
    public bool ClipIsCurrent(Movie movie, MovieRecord rec)
    {
        // The audio track wanted now (known once the file was probed this run), else the one the clip was made with.
        string audio = _sources.TryGetValue(movie.Id, out var src) && src.Path == movie.Path
            && _sourceLang.TryGetValue(movie.Id, out var l) && l == AudioPreference(movie) ? AudioKey(src) : rec.AudioKey ?? string.Empty;
        return rec.ClipFingerprint is not null && rec.ClipFingerprint == Fingerprint(rec, Config.ToClipSettings(), audio) && File.Exists(TrailerPath(movie));
    }

    /// <summary>"" when the clip uses the file's default audio track, else "a{index}".</summary>
    public static string AudioKey(SourceInfo s)
        => s.AudioIsDefault || s.AudioStreamIndex < 0 ? string.Empty : "a" + s.AudioStreamIndex.ToString(CultureInfo.InvariantCulture);

    private MovieRecord Attention(MovieRecord rec, string reason)
    {
        rec.Status = ClipStatus.Attention;
        rec.Reason = reason;
        _store.Save(rec);
        return rec;
    }

    private async Task<MovieSignals> ExtractSignalsAsync(Movie movie, SourceInfo source, (string Dir, int TilesX, int TilesY, int Width, double Interval) t, CancellationToken ct)
    {
        var signals = new MovieSignals { DurationSeconds = source.DurationSeconds };

        // Count from the duration, not TrickplayInfo.ThumbnailCount: Jellyfin sometimes stores the sheet count there.
        int count = (int)Math.Ceiling(source.DurationSeconds / t.Interval);
        await Extractor.ExtractTrickplayAsync(signals, t.Dir, t.TilesX, t.TilesY, t.Interval, count, ct).ConfigureAwait(false);

        var kf = _keyframes.GetKeyframeData(movie.Id).FirstOrDefault();
        if (kf is not null)
        {
            SignalExtractor.SetKeyframes(signals, kf.KeyframeTicks.Select(x => x / 10_000_000.0));
        }

        _store.SaveSignals(movie.Id, signals);
        return signals;
    }

    private async Task<Exclusions> ExclusionsAsync(Movie movie, double duration)
    {
        double? introEnd = null, creditsStart = null;
        try
        {
            var segs = await _segments.GetSegmentsAsync(movie, [MediaSegmentType.Intro, MediaSegmentType.Outro], _library.GetLibraryOptions(movie), false).ConfigureAwait(false);
            foreach (var s in segs)
            {
                double start = s.StartTicks / 10_000_000.0, end = s.EndTicks / 10_000_000.0;
                if (s.Type == MediaSegmentType.Intro && end < duration * 0.5)
                {
                    introEnd = Math.Max(introEnd ?? 0, end);
                }
                else if (s.Type == MediaSegmentType.Outro && start > duration * 0.5)
                {
                    creditsStart = Math.Min(creditsStart ?? double.MaxValue, start);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "No media segments for {Movie}", movie.Name);
        }

        creditsStart ??= SegmentPlanner.CreditsFromChapters(
            _chapters.GetChapters(movie.Id).Select(c => new Chapter(c.StartPositionTicks / 10_000_000.0, c.Name ?? string.Empty)),
            duration);
        return new Exclusions { IntroEnd = introEnd, CreditsStart = creditsStart };
    }

    /// <summary>The trickplay sheet folder (closest to 320 px wide), wherever Jellyfin keeps it.</summary>
    public async Task<(string Dir, int TilesX, int TilesY, int Width, double Interval)?> TileDirectoryAsync(Movie movie)
    {
        if (_tileDirs.TryGetValue(movie.Id, out var cached) && File.Exists(Path.Combine(cached.Dir, "0.jpg")))
        {
            return cached;
        }

        var res = await _trickplay.GetTrickplayResolutions(movie.Id).ConfigureAwait(false);
        if (res.Count == 0)
        {
            return null;
        }

        var info = res.Values.OrderBy(i => Math.Abs(i.Width - 320)).First();
        bool withMedia = _library.GetLibraryOptions(movie).SaveTrickplayWithMedia;
        foreach (var saveWithMedia in new[] { withMedia, !withMedia })
        {
            var tile0 = await _trickplay.GetTrickplayTilePathAsync(movie, info.Width, 0, saveWithMedia).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(tile0) && File.Exists(tile0))
            {
                var found = (Path.GetDirectoryName(tile0)!, info.TileWidth, info.TileHeight, info.Width, info.Interval / 1000.0);
                _tileDirs[movie.Id] = found;
                return found;
            }
        }

        return null;
    }

    /// <summary>ffprobe facts about the source (cached per run).</summary>
    public async Task<SourceInfo> SourceAsync(Movie movie, CancellationToken ct)
    {
        string lang = AudioPreference(movie);
        if (_sources.TryGetValue(movie.Id, out var s) && s.Path == movie.Path && _sourceLang.TryGetValue(movie.Id, out var l) && l == lang)
        {
            return s;
        }

        s = await Extractor.ProbeAsync(movie.Path, lang, ct).ConfigureAwait(false);
        _sources[movie.Id] = s;
        _sourceLang[movie.Id] = lang;
        return s;
    }

    // ------------------------------------------------------------------ rendering

    /// <summary>Renders the clip to a hidden temp file, then swaps it in and lets Jellyfin attach it.</summary>
    public async Task RenderAsync(Movie movie, MovieRecord rec, CancellationToken ct, IProgress<double>? progress = null)
    {
        if (rec.Segments.Count == 0)
        {
            throw new InvalidOperationException("No moments picked yet.");
        }

        var settings = Config.ToClipSettings() with { VideoEncoder = UseGpu ? "h264_nvenc" : "libx264" };
        var source = await SourceAsync(movie, ct).ConfigureAwait(false);
        string final = TrailerPath(movie);
        string temp = Path.Combine(Path.GetDirectoryName(final)!, "." + Path.GetFileNameWithoutExtension(final) + ".partial.mp4");
        string audioKey = AudioKey(source);
        string fingerprint = Fingerprint(rec, settings, audioKey);

        if (File.Exists(final) && !await IsOursAsync(final, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A trailer file the plugin didn't make is already there; it was left alone.");
        }

        _monitor.ReportFileSystemChangeBeginning(final);
        try
        {
            var segments = rec.Segments.Select(s => new ClipSegment(s.Start, s.Length)).ToList();
            var renderer = new ClipRenderer(_encoder.EncoderPath);
            RenderProgress.Phase = settings.CropBlackBars ? "Checking black bars" : "Encoding";
            var crop = settings.CropBlackBars ? await renderer.DetectCropAsync(source, segments, ct).ConfigureAwait(false) : null;
            LastCrop = crop is not null;
            RenderProgress.Phase = "Encoding";
            if (crop is not null)
            {
                _log.LogInformation("Removing black bars from {Movie}: {W}x{H} of {SW}x{SH}", movie.Name, crop.Width, crop.Height, source.Width, source.Height);
            }

            try
            {
                await renderer.RenderAsync(source, segments, settings, temp, fingerprint, ct, progress, crop).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex) when (settings.VideoEncoder != "libx264")
            {
                // GPU busy, too old or missing: use the CPU from now on.
                _log.LogWarning("GPU encoding failed, using the CPU instead: {Error}", ex.Message);
                _gpuFailed = true;
                DeleteQuietly(temp);
                await renderer.RenderAsync(source, segments, settings with { VideoEncoder = "libx264" }, temp, fingerprint, ct, progress, crop).ConfigureAwait(false);
            }
            RenderProgress.Phase = "Finishing";
            File.Move(temp, final, true);
        }
        finally
        {
            DeleteQuietly(temp);
            _monitor.ReportFileSystemChangeComplete(final, false);
        }

        rec.ClipFingerprint = fingerprint;
        rec.AudioKey = audioKey.Length > 0 ? audioKey : null;
        rec.ClipPath = final;
        rec.ClipSizeMb = Math.Round(new FileInfo(final).Length / 1048576.0, 1);
        rec.RenderedUtc = DateTime.UtcNow;
        rec.Error = null;
        rec.NeedsCheck = false;
        rec.Status = ClipStatus.Done;
        _store.Save(rec);
        await RefreshAsync(movie, ct).ConfigureAwait(false);
        _log.LogInformation("Rendered preview clip for {Movie} ({Size} MB)", movie.Name, rec.ClipSizeMb);
    }

    /// <summary>Deletes the clip, but only if the plugin made it.</summary>
    public async Task<bool> RemoveClipAsync(Movie movie, MovieRecord rec, CancellationToken ct)
    {
        string path = rec.ClipPath ?? TrailerPath(movie);
        if (!File.Exists(path) || !await IsOursAsync(path, ct).ConfigureAwait(false))
        {
            return false;
        }

        File.Delete(path);
        rec.ClipFingerprint = null;
        rec.ClipPath = null;
        rec.ClipSizeMb = null;
        _store.Save(rec);
        await RefreshAsync(movie, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes a clip left behind by a movie that is gone, if (and only if) it is ours.</summary>
    public async Task CleanUpOrphanAsync(MovieRecord rec, CancellationToken ct)
    {
        if (rec.ClipPath is { } path && File.Exists(path) && !File.Exists(rec.Path) && await IsOursAsync(path, ct).ConfigureAwait(false))
        {
            File.Delete(path);
            _log.LogInformation("Removed preview clip of a deleted movie: {Path}", path);
        }

        _store.Delete(rec.Id);
    }

    private Task RefreshAsync(Movie movie, CancellationToken ct)
        => movie.RefreshMetadata(
            new MetadataRefreshOptions(new DirectoryService(_fileSystem))
            {
                // Only re-read the folder so the new trailer is picked up; no online lookups or image downloads.
                MetadataRefreshMode = MetadataRefreshMode.ValidationOnly,
                ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
            },
            ct);

    /// <summary>True when the file carries our ownership tag.</summary>
    public async Task<bool> IsOursAsync(string path, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(
            _encoder.ProbePath,
            ["-v", "error", "-show_entries", "format_tags=comment", "-of", "default=nw=1:nk=1", path],
            ct).ConfigureAwait(false);
        return r.ExitCode == 0 && r.StdOut.TrimStart().StartsWith(ClipRenderer.OwnershipTag + ":", StringComparison.Ordinal);
    }

    private async Task<bool> HasForeignTrailerAsync(Movie movie, CancellationToken ct)
    {
        string ours = TrailerPath(movie);
        foreach (var t in movie.LocalTrailers)
        {
            if (!string.IsNullOrEmpty(t.Path) && !string.Equals(t.Path, ours, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return File.Exists(ours) && !await IsOursAsync(ours, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ fingerprints

    private static string PlanKey(ClipSettings s) => Hash(string.Join(
        '|',
        s.ClipLengthSeconds,
        s.SegmentCount,
        s.SkipStartSeconds,
        s.SpoilerLimitPercent,
        s.SkipCredits,
        s.SkipIntroSegments,
        s.MinGapSeconds,
        s.SoundWeight,
        SignalExtractor.SignalVersion));

    /// <summary>NVENC when Jellyfin's transcoding uses it and the user allows it (and it hasn't failed this session).</summary>
    /// <summary>True when the last render removed black bars (shown in the editor's progress line).</summary>
    public bool LastCrop { get; private set; }

    public bool UseGpu
    {
        get
        {
            if (!Config.UseHardwareEncoding || _gpuFailed)
            {
                return false;
            }

            var enc = _serverConfig.GetEncodingOptions();
            return enc.HardwareAccelerationType == MediaBrowser.Model.Entities.HardwareAccelerationType.nvenc && enc.EnableHardwareEncoding;
        }
    }

    /// <summary>Changes whenever the clip would come out different.</summary>
    public static string Fingerprint(MovieRecord rec, ClipSettings s, string audioKey = "") => Hash(string.Join(
        '|',
        rec.SourceSize,
        rec.SourceModifiedUtc.Ticks,
        string.Join(',', rec.Segments.Select(x => $"{x.Start:0.###}+{x.Length:0.###}")),
        s.OutputHeight,
        s.Crf,
        s.AudioBitrateKbps,
        s.NormalizeLoudness,
        s.FadeSeconds,
        s.CropBlackBars) + (audioKey.Length > 0 ? "|" + audioKey : string.Empty));

    private static string Hash(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

    /// <summary>Deletes a temp file, retrying briefly; never throws, so it can't hide the real error (or a Stop).</summary>
    private void DeleteQuietly(string path)
    {
        for (int attempt = 0; attempt < 10 && File.Exists(path); attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 9)
                {
                    _log.LogWarning(ex, "Could not delete the temporary file {Path}", path);
                    return;
                }

                Thread.Sleep(300);
            }
        }
    }
}
