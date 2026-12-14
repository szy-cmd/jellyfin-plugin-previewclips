using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.PreviewClips.Core;

/// <summary>Extracts the signals the planner scores with, using only ffmpeg/ffprobe.</summary>
public sealed class SignalExtractor
{
    /// <summary>Bump when extraction changes so cached signals are recomputed.</summary>
    public const int SignalVersion = 1;

    private readonly string _ffmpeg;
    private readonly string _ffprobe;

    public SignalExtractor(string ffmpegPath, string ffprobePath)
    {
        _ffmpeg = ffmpegPath;
        _ffprobe = ffprobePath;
    }

    // ---------------------------------------------------------------- probe

    public async Task<SourceInfo> ProbeAsync(string path, string preferredAudioLanguage, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(
            _ffprobe,
            ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", path],
            ct,
            lowPriority: false).ConfigureAwait(false);
        if (r.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffprobe failed ({r.ExitCode}): {Tail(r.StdErr)}");
        }

        using var doc = JsonDocument.Parse(r.StdOut);
        var root = doc.RootElement;
        double duration = ParseDouble(root.GetProperty("format"), "duration");

        int width = 0, height = 0;
        double sar = 1;
        bool hdr = false;
        var audio = new List<(int Index, string Lang, bool IsDefault, bool IsCommentary)>();
        foreach (var s in root.GetProperty("streams").EnumerateArray())
        {
            var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
            int index = s.GetProperty("index").GetInt32();
            bool attached = s.TryGetProperty("disposition", out var disp)
                && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1;
            if (type == "video" && !attached && width == 0)
            {
                width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                var transfer = s.TryGetProperty("color_transfer", out var ct2) ? ct2.GetString() : null;
                hdr = transfer is "smpte2084" or "arib-std-b67";
                sar = ParseRatio(s.TryGetProperty("sample_aspect_ratio", out var sa) ? sa.GetString() : null);
            }
            else if (type == "audio")
            {
                string lang = string.Empty, title = string.Empty;
                if (s.TryGetProperty("tags", out var tags))
                {
                    lang = tags.TryGetProperty("language", out var l) ? l.GetString() ?? string.Empty : string.Empty;
                    title = tags.TryGetProperty("title", out var ti) ? ti.GetString() ?? string.Empty : string.Empty;
                }

                bool isDefault = disp.ValueKind == JsonValueKind.Object
                    && disp.TryGetProperty("default", out var d) && d.GetInt32() == 1;
                bool commentary = title.Contains("comment", StringComparison.OrdinalIgnoreCase)
                    || (disp.ValueKind == JsonValueKind.Object && disp.TryGetProperty("comment", out var c) && c.GetInt32() == 1);
                audio.Add((index, lang, isDefault, commentary));
            }
        }

        var candidates = audio.Where(a => !a.IsCommentary).ToList();
        if (candidates.Count == 0)
        {
            candidates = audio;
        }

        // The track a player would pick on its own: the default one, else the first.
        int defaultIndex = candidates.Where(a => a.IsDefault).Select(a => a.Index).Cast<int?>().FirstOrDefault()
            ?? candidates.Select(a => a.Index).Cast<int?>().FirstOrDefault()
            ?? -1;
        // Wanted languages in order ("jpn,eng"); the first one the file has wins, else its default track.
        int audioIndex = defaultIndex;
        foreach (var want in preferredAudioLanguage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = candidates.FindIndex(a => LanguageMatches(a.Lang, want));
            if (match >= 0)
            {
                audioIndex = candidates[match].Index;
                break;
            }
        }

        var chapters = new List<Chapter>();
        if (root.TryGetProperty("chapters", out var chs))
        {
            foreach (var ch in chs.EnumerateArray())
            {
                string name = ch.TryGetProperty("tags", out var tg) && tg.TryGetProperty("title", out var tt) ? tt.GetString() ?? string.Empty : string.Empty;
                chapters.Add(new Chapter(ParseDouble(ch, "start_time"), name));
            }
        }

        return new SourceInfo
        {
            Path = path,
            DurationSeconds = duration,
            Width = width,
            Height = height,
            SampleAspect = sar,
            IsHdr = hdr,
            AudioStreamIndex = audioIndex,
            AudioIsDefault = audioIndex == defaultIndex,
            AudioLanguage = audio.FirstOrDefault(a => a.Index == audioIndex).Lang ?? string.Empty,
            Chapters = chapters,
        };
    }

    // ---------------------------------------------------------------- trickplay

    /// <summary>
    /// Reads Jellyfin trickplay tile sheets (0.jpg, 1.jpg, ...) and returns per-thumbnail luma,
    /// saturation and change-vs-previous. Takes well under a second per movie.
    /// </summary>
    public async Task ExtractTrickplayAsync(
        MovieSignals signals,
        string tileDirectory,
        int tilesX,
        int tilesY,
        double intervalSeconds,
        int thumbnailCount,
        CancellationToken ct)
    {
        if (!File.Exists(Path.Combine(tileDirectory, "0.jpg")))
        {
            return;
        }

        var luma = new List<float>();
        var sat = new List<float>();
        var change = new List<float>();
        float y = 0, s = 0, c = 0;
        bool inFrame = false;

        void Flush()
        {
            if (inFrame)
            {
                luma.Add(y);
                sat.Add(s);
                change.Add(c);
            }
        }

        var r = await ProcessRunner.RunAsync(
            _ffmpeg,
            [
                "-hide_banner", "-loglevel", "error",
                "-framerate", "1", "-start_number", "0",
                "-i", Path.Combine(tileDirectory, "%d.jpg"),
                "-vf", $"untile={tilesX}x{tilesY},signalstats,scdet=threshold=100,metadata=mode=print:file=-",
                "-f", "null", "-",
            ],
            ct,
            line =>
            {
                if (line.StartsWith("frame:", StringComparison.Ordinal))
                {
                    Flush();
                    inFrame = true;
                    y = s = c = 0;
                }
                else if (TryValue(line, "lavfi.signalstats.YAVG=", out var v))
                {
                    y = v;
                }
                else if (TryValue(line, "lavfi.signalstats.SATAVG=", out v))
                {
                    s = v;
                }
                else if (TryValue(line, "lavfi.scd.score=", out v))
                {
                    c = v;
                }
            }).ConfigureAwait(false);
        Flush();

        if (r.ExitCode != 0)
        {
            throw new InvalidOperationException($"trickplay analysis failed ({r.ExitCode}): {Tail(r.StdErr)}");
        }

        int n = thumbnailCount > 0 ? Math.Min(thumbnailCount, luma.Count) : luma.Count;
        signals.ThumbIntervalSeconds = intervalSeconds;
        signals.ThumbLuma = luma.Take(n).ToArray();
        signals.ThumbSaturation = sat.Take(n).ToArray();
        signals.ThumbChange = change.Take(n).ToArray();
        if (signals.ThumbChange.Length > 0)
        {
            signals.ThumbChange[0] = 0; // first frame has no predecessor
        }
    }

    // ---------------------------------------------------------------- keyframes

    /// <summary>
    /// Stores keyframe timestamps. They must come from a container index (e.g. Jellyfin's
    /// MatroskaKeyframeExtractor reads MKV Cues in milliseconds); scanning packets would read the
    /// entire file (25+ GB for a 4K remux), so there is deliberately no ffprobe scan here.
    /// </summary>
    public static void SetKeyframes(MovieSignals signals, IEnumerable<double> keyframeSeconds)
    {
        var list = keyframeSeconds.Select(t => (float)t).ToList();
        list.Sort();
        signals.Keyframes = list.ToArray();
    }

    // ---------------------------------------------------------------- loudness

    /// <summary>Audio RMS level per second over the whole film (decodes audio only).</summary>
    public async Task ExtractLoudnessAsync(MovieSignals signals, SourceInfo source, CancellationToken ct)
    {
        if (source.AudioStreamIndex < 0)
        {
            return;
        }

        var levels = new List<float>(8192);
        var r = await ProcessRunner.RunAsync(
            _ffmpeg,
            [
                "-hide_banner", "-loglevel", "error",
                "-i", source.Path,
                "-map", $"0:{source.AudioStreamIndex.ToString(CultureInfo.InvariantCulture)}",
                "-vn", "-sn", "-dn",
                "-af", "aformat=channel_layouts=mono,aresample=8000,asetnsamples=n=8000:p=0,"
                     + "astats=metadata=1:reset=1:measure_perchannel=none:measure_overall=RMS_level,"
                     + "ametadata=mode=print:key=lavfi.astats.Overall.RMS_level:file=-",
                "-f", "null", "-",
            ],
            ct,
            line =>
            {
                const string key = "lavfi.astats.Overall.RMS_level=";
                if (line.StartsWith(key, StringComparison.Ordinal))
                {
                    var v = line.AsSpan(key.Length);
                    levels.Add(float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f)
                        ? Math.Max(f, -120f)
                        : -120f);
                }
            }).ConfigureAwait(false);
        if (r.ExitCode != 0)
        {
            throw new InvalidOperationException($"loudness analysis failed ({r.ExitCode}): {Tail(r.StdErr)}");
        }

        signals.LoudnessDb = levels.ToArray();
    }

    /// <summary>
    /// Mean audio RMS level (dBFS) of each window, seeking straight to it, so only the windows are read
    /// from disk. ~18 ten-second windows of a 4K remux take a few seconds instead of minutes.
    /// </summary>
    public async Task<float[]> MeasureWindowLoudnessAsync(SourceInfo source, IReadOnlyList<TimeRange> windows, CancellationToken ct, int parallel = 3)
    {
        var result = new float[windows.Count];
        if (source.AudioStreamIndex < 0)
        {
            return result;
        }

        var inv = CultureInfo.InvariantCulture;
        await Parallel.ForAsync(0, windows.Count, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = ct }, async (i, token) =>
        {
            var w = windows[i];
            var r = await ProcessRunner.RunAsync(
                _ffmpeg,
                [
                    "-hide_banner", "-nostats", "-loglevel", "info",
                    "-ss", w.Start.ToString("0.###", inv), "-t", w.Length.ToString("0.###", inv),
                    "-i", source.Path,
                    "-map", $"0:{source.AudioStreamIndex.ToString(inv)}", "-vn", "-sn", "-dn",
                    "-af", "aformat=channel_layouts=mono,aresample=8000,astats=measure_perchannel=none:measure_overall=RMS_level",
                    "-f", "null", "-",
                ],
                token).ConfigureAwait(false);
            const string key = "RMS level dB:";
            int at = r.StdErr.LastIndexOf(key, StringComparison.Ordinal);
            result[i] = at >= 0
                && float.TryParse(r.StdErr.AsSpan(at + key.Length).Trim().ToString().Split('\n', '\r')[0], NumberStyles.Float, inv, out var db)
                && float.IsFinite(db)
                    ? db
                    : -120f;
        }).ConfigureAwait(false);
        return result;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Finds "<width> - <tx>x<ty>" folders inside a "*.trickplay" directory.</summary>
    public static (string Dir, int Width, int TilesX, int TilesY)? FindTrickplayFolder(string trickplayRoot, int preferredWidth = 320)
    {
        if (!Directory.Exists(trickplayRoot))
        {
            return null;
        }

        var found = new List<(string, int, int, int)>();
        foreach (var dir in Directory.EnumerateDirectories(trickplayRoot))
        {
            var name = Path.GetFileName(dir);
            var parts = name.Split(" - ");
            if (parts.Length != 2 || !int.TryParse(parts[0], out var w))
            {
                continue;
            }

            var xy = parts[1].Split('x');
            if (xy.Length == 2 && int.TryParse(xy[0], out var tx) && int.TryParse(xy[1], out var ty))
            {
                found.Add((dir, w, tx, ty));
            }
        }

        if (found.Count == 0)
        {
            return null;
        }

        // Smallest width >= preferred, else the largest available.
        return found.OrderBy(f => f.Item2 >= preferredWidth ? f.Item2 : int.MaxValue - f.Item2).First();
    }

    /// <summary>True when a stream's language tag ("eng", "en", "English") is the wanted one ("eng").</summary>
    public static bool LanguageMatches(string tag, string wanted)
    {
        if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(wanted))
        {
            return false;
        }

        if (tag.Equals(wanted, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var c = CultureInfo.GetCultureInfo(tag.Length == 3 ? tag[..2] : tag);
            return c.ThreeLetterISOLanguageName.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || c.EnglishName.Equals(tag, StringComparison.OrdinalIgnoreCase) && c.ThreeLetterISOLanguageName.Equals(wanted, StringComparison.OrdinalIgnoreCase);
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Parses "a:b" (ffprobe ratio); 1 when missing, "0:1" or "1:1".</summary>
    public static double ParseRatio(string? r)
    {
        var p = r?.Split(':');
        return p is { Length: 2 }
            && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
            && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
            && a > 0 && b > 0 ? a / b : 1;
    }

    public static string Tail(string s, int max = 1500) => s.Length <= max ? s.Trim() : s[^max..].Trim();

    private static bool TryValue(string line, string key, out float value)
    {
        value = 0;
        return line.StartsWith(key, StringComparison.Ordinal)
            && float.TryParse(line.AsSpan(key.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static double ParseDouble(JsonElement e, string prop)
        => e.TryGetProperty(prop, out var v) && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
}
