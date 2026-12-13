using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.PreviewClips.Core;

/// <summary>
/// Chooses spoiler-safe, lively segments from cached signals. Pure and fast (milliseconds),
/// so the UI can re-plan instantly while the user changes settings.
/// </summary>
/// <remarks>
/// Per second we compute a score from percentile ranks (so it adapts to each film's own range):
/// audio loudness, cut density (keyframes), visual change and colourfulness (trickplay).
/// The allowed range is split into N zones, one segment per zone, which spreads the clip across
/// the film like a real trailer, and shrinking zone borders by half the minimum gap guarantees spacing.
/// </remarks>
public static partial class SegmentPlanner
{
    private const float DarkLuma = 28f;       // mean luma below this ≈ black / very dark frame
    private const float SilentDb = -50f;      // RMS below this ≈ silence

    /// <summary>Plans with quick signals only (trickplay + keyframes, plus full-film sound if cached).</summary>
    public static ClipPlan Plan(MovieSignals signals, ClipSettings settings, Exclusions exclusions)
        => Plan(signals, settings, exclusions, null);

    /// <summary>
    /// Plans segments. When <paramref name="candidateSoundDb"/> holds the measured loudness of the
    /// candidate windows (see <see cref="CandidateWindows"/>), each zone picks the candidate with the
    /// best combined pace + sound rank instead of the best pace alone ("refine the finalists").
    /// </summary>
    public static ClipPlan Plan(MovieSignals signals, ClipSettings settings, Exclusions exclusions, IReadOnlyDictionary<double, float>? candidateSoundDb)
    {
        var z = BuildZones(signals, settings, exclusions);
        if (z.Fallback is { } fb)
        {
            return fb;
        }

        // Which candidate per zone?
        var all = z.Zones.SelectMany((c, k) => c.Select(x => (Zone: k, x.Start, x.Score))).ToList();
        var chosen = new (double Start, double Score)[z.Zones.Count];
        bool useSound = candidateSoundDb is not null && all.All(c => candidateSoundDb.ContainsKey(c.Start)) && all.Count > 1;
        if (useSound)
        {
            var quickRank = Ranks(all.Select(c => (float)c.Score).ToArray());
            var soundRank = Ranks(all.Select(c => candidateSoundDb![c.Start]).ToArray());
            double w = Math.Clamp(settings.SoundWeight, 0, 1);
            var best = new double[z.Zones.Count];
            Array.Fill(best, double.MinValue);
            for (int i = 0; i < all.Count; i++)
            {
                double v = ((1 - w) * quickRank[i]) + (w * soundRank[i]);
                if (v > best[all[i].Zone])
                {
                    best[all[i].Zone] = v;
                    chosen[all[i].Zone] = (all[i].Start, all[i].Score);
                }
            }

            z.Notes.Remove("No audio loudness data (quick analysis).");
            z.Notes.Add($"Refined with sound from {all.Count} candidate moments.");
        }
        else
        {
            for (int k = 0; k < z.Zones.Count; k++)
            {
                chosen[k] = z.Zones[k].Count > 0 ? (z.Zones[k][0].Start, z.Zones[k][0].Score) : (z.ZoneBounds[k].Start, 0);
            }
        }

        var segments = new List<ClipSegment>(chosen.Length);
        for (int k = 0; k < chosen.Length; k++)
        {
            double snapped = SnapToCut(signals.Keyframes, chosen[k].Start, z.ZoneBounds[k].Start, z.ZoneBounds[k].End);
            segments.Add(new ClipSegment(Math.Round(snapped, 3), z.SegLen) { Score = Math.Round(Math.Max(0, chosen[k].Score), 3) });
        }

        return new ClipPlan(segments, z.Allowed, z.Score, z.Notes);
    }

    /// <summary>
    /// The finalists worth measuring sound for: up to <paramref name="perZone"/> non-overlapping windows
    /// per zone, best pace first. Measuring only these reads ~3 minutes of a film instead of all of it.
    /// </summary>
    public static IReadOnlyList<TimeRange> CandidateWindows(MovieSignals signals, ClipSettings settings, Exclusions exclusions, int perZone = 6)
    {
        var z = BuildZones(signals, settings, exclusions, perZone);
        return z.Fallback is not null ? [] : z.Zones.SelectMany(c => c.Select(x => new TimeRange(x.Start, x.Start + z.SegLen))).ToList();
    }

    private sealed record ZonePlan(
        List<List<(double Start, double Score)>> Zones,
        List<TimeRange> ZoneBounds,
        TimeRange Allowed,
        float[] Score,
        double SegLen,
        List<string> Notes,
        ClipPlan? Fallback);

    private static ZonePlan BuildZones(MovieSignals signals, ClipSettings settings, Exclusions exclusions, int perZone = 6)
    {
        var notes = new List<string>();
        double duration = signals.DurationSeconds;
        int seconds = (int)Math.Ceiling(duration);
        double segLen = Math.Max(1, settings.SegmentLength);
        int count = Math.Max(1, settings.SegmentCount);

        var allowed = AllowedRange(duration, settings, exclusions, notes);
        var score = ScorePerSecond(signals, seconds, notes);

        // Not enough room: shrink the gap, then the number of segments.
        double gap = settings.MinGapSeconds;
        while (count > 1 && allowed.Length < (count * segLen) + ((count - 1) * gap))
        {
            if (gap > 5)
            {
                gap = Math.Max(5, gap / 2);
                continue;
            }

            count--;
            notes.Add($"Allowed range too short; reduced to {count} segment(s).");
        }

        if (allowed.Length < segLen)
        {
            notes.Add("Allowed range is shorter than one segment; using the start of the range.");
            var fb = new ClipPlan([new ClipSegment(allowed.Start, Math.Min(segLen, Math.Max(1, duration - allowed.Start)))], allowed, score, notes);
            return new ZonePlan([], [], allowed, score, segLen, notes, fb);
        }

        var prefix = Prefix(score);
        double zoneLen = allowed.Length / count;

        // Spread the clip out: neighbours are at least a quarter-zone apart (or the configured gap),
        // as long as each zone still has room for a segment.
        gap = Math.Max(gap, Math.Min(zoneLen * 0.25, zoneLen - segLen));
        var zones = new List<List<(double, double)>>(count);
        var bounds = new List<TimeRange>(count);
        for (int k = 0; k < count; k++)
        {
            double zs = allowed.Start + (k * zoneLen) + (k > 0 ? gap / 2 : 0);
            double ze = allowed.Start + ((k + 1) * zoneLen) - (k < count - 1 ? gap / 2 : 0);
            double lastStart = Math.Max(zs, ze - segLen);
            bounds.Add(new TimeRange(zs, lastStart));

            var windows = new List<(double Start, double Score)>();
            for (double s = zs; s <= lastStart + 1e-6; s += 1)
            {
                windows.Add((s, WindowScore(signals, prefix, s, segLen, exclusions)));
            }

            // Greedy: best windows first, skipping ones that overlap an already chosen candidate.
            var picked = new List<(double, double)>();
            foreach (var w in windows.OrderByDescending(w => w.Score))
            {
                if (picked.Count >= perZone)
                {
                    break;
                }

                if (picked.All(p => Math.Abs(p.Item1 - w.Start) >= segLen))
                {
                    picked.Add(w);
                }
            }

            zones.Add(picked);
        }

        return new ZonePlan(zones, bounds, allowed, score, segLen, notes, null);
    }

    /// <summary>Spoiler-safe range: after the opening/intro, before the spoiler limit and credits.</summary>
    public static TimeRange AllowedRange(double duration, ClipSettings settings, Exclusions exclusions, List<string>? notes = null)
    {
        double start = settings.SkipStartSeconds;
        if (settings.SkipIntroSegments && exclusions.IntroEnd is { } introEnd && introEnd < duration * 0.5)
        {
            start = Math.Max(start, introEnd + 5);
        }

        double end = duration * Math.Clamp(settings.SpoilerLimitPercent, 1, 100) / 100.0;
        if (settings.SkipCredits)
        {
            if (exclusions.CreditsStart is { } credits && credits > duration * 0.5)
            {
                end = Math.Min(end, credits - 10);
            }
            else
            {
                end = Math.Min(end, duration * 0.92);
                notes?.Add("Credits start unknown; assuming the last 8 % is credits.");
            }
        }

        // Very short videos: fall back to the middle of the film rather than nothing.
        if (end - start < settings.SegmentLength)
        {
            start = Math.Min(start, duration * 0.1);
            end = Math.Max(end, Math.Min(duration, start + settings.ClipLengthSeconds));
        }

        return new TimeRange(Math.Max(0, start), Math.Min(duration, end));
    }

    /// <summary>Credits start from chapter names ("Credits", "End Credits", "End Titles") in the last 25 %.</summary>
    public static double? CreditsFromChapters(IEnumerable<Chapter> chapters, double duration)
        => chapters
            .Where(c => c.Start > duration * 0.75 && CreditsRegex().IsMatch(c.Name))
            .Select(c => (double?)c.Start)
            .FirstOrDefault();

    /// <summary>One ranked signal (0..1 per second) and its weight in the liveliness score.</summary>
    public sealed record ScoreComponent(string Name, float[] Values, float Weight);

    /// <summary>
    /// Weights favour pace (scene cuts 35 % + motion 30 % = 65 %) over sound (25 %) and colour (10 %):
    /// trailers are cut from busy, fast-moving moments. Missing signals are simply left out.
    /// </summary>
    public static IReadOnlyList<ScoreComponent> ScoreComponents(MovieSignals s, int seconds, List<string>? notes = null)
    {
        seconds = Math.Max(1, seconds);
        var parts = new List<ScoreComponent>();

        if (s.Keyframes.Length > 10)
        {
            var density = new float[seconds];
            foreach (var k in s.Keyframes)
            {
                int i = (int)k;
                if (i >= 0 && i < seconds)
                {
                    density[i] += 1;
                }
            }

            var dens = Smooth(density, 5);
            if (Variance(dens) > 1e-4)
            {
                parts.Add(new("cuts", Ranks(dens), 0.35f));
            }
            else
            {
                notes?.Add("Keyframes are evenly spaced (fixed GOP); cut density ignored.");
            }
        }

        if (s.ThumbIntervalSeconds > 0 && s.ThumbLuma.Length > 0)
        {
            var change = new float[seconds];
            var sat = new float[seconds];
            for (int t = 0; t < seconds; t++)
            {
                int i = Math.Min(s.ThumbLuma.Length - 1, (int)(t / s.ThumbIntervalSeconds));
                int next = Math.Min(s.ThumbChange.Length - 1, i + 1);
                change[t] = Math.Max(s.ThumbChange[i], s.ThumbChange[next]);
                sat[t] = s.ThumbLuma[i] < DarkLuma ? 0 : s.ThumbSaturation[i];
            }

            parts.Add(new("motion", Ranks(change), 0.30f));
            if (Math.Sqrt(Variance(s.ThumbSaturation)) >= 2.0)
            {
                parts.Add(new("colour", Ranks(sat), 0.10f));
            }
            else
            {
                notes?.Add("Colour barely varies (black-and-white film?); colour ignored.");
            }
        }
        else
        {
            notes?.Add("No trickplay data; visual signals skipped.");
        }

        if (s.LoudnessDb.Length > 0)
        {
            var loud = new float[seconds];
            for (int t = 0; t < seconds; t++)
            {
                loud[t] = t < s.LoudnessDb.Length ? Math.Clamp(s.LoudnessDb[t], -70f, 0f) : -70f;
            }

            parts.Add(new("sound", Ranks(Smooth(loud, 2)), 0.25f));
        }
        else
        {
            notes?.Add("No audio loudness data (quick analysis).");
        }

        return parts;
    }

    /// <summary>Combined 0..1 liveliness per second (the curve shown above the timeline).</summary>
    public static float[] ScorePerSecond(MovieSignals s, int seconds, List<string>? notes = null)
        => Combine(ScoreComponents(s, seconds, notes), Math.Max(1, seconds));

    public static float[] Combine(IReadOnlyList<ScoreComponent> parts, int seconds)
    {
        var score = new float[seconds];
        float total = parts.Sum(p => p.Weight);
        if (total <= 0)
        {
            Array.Fill(score, 0.5f);
            return score;
        }

        foreach (var p in parts)
        {
            for (int t = 0; t < seconds; t++)
            {
                score[t] += p.Values[t] * p.Weight / total;
            }
        }

        return score;
    }

    private static double WindowScore(MovieSignals s, double[] prefix, double start, double length, Exclusions ex)
    {
        int a = (int)Math.Floor(start), b = Math.Min(prefix.Length - 1, (int)Math.Ceiling(start + length));
        if (b <= a)
        {
            return double.MinValue;
        }

        double v = (prefix[b] - prefix[a]) / (b - a);

        foreach (var r in ex.Ranges)
        {
            if (r.Overlaps(start, start + length))
            {
                return double.MinValue;
            }
        }

        // Penalise black frames and silence inside the window.
        if (s.ThumbIntervalSeconds > 0 && s.ThumbLuma.Length > 0)
        {
            int i0 = (int)Math.Ceiling(start / s.ThumbIntervalSeconds);
            int i1 = (int)Math.Floor((start + length) / s.ThumbIntervalSeconds);
            for (int i = i0; i <= i1 && i < s.ThumbLuma.Length; i++)
            {
                if (s.ThumbLuma[i] < DarkLuma)
                {
                    v -= 0.25;
                }
            }
        }

        if (s.LoudnessDb.Length > 0)
        {
            int silent = 0;
            for (int t = a; t < b && t < s.LoudnessDb.Length; t++)
            {
                if (s.LoudnessDb[t] < SilentDb)
                {
                    silent++;
                }
            }

            v -= 0.5 * silent / (b - a);
        }

        return v;
    }

    /// <summary>Moves a start to the nearest keyframe (≈ shot cut) within ±2 s, staying in the zone.</summary>
    internal static double SnapToCut(float[] keyframes, double start, double min, double max)
    {
        if (keyframes.Length == 0)
        {
            return start;
        }

        int idx = Array.BinarySearch(keyframes, (float)start);
        if (idx < 0)
        {
            idx = ~idx;
        }

        double best = start, bestDist = 2.0001;
        for (int i = Math.Max(0, idx - 3); i < Math.Min(keyframes.Length, idx + 3); i++)
        {
            double d = Math.Abs(keyframes[i] - start);
            if (d < bestDist && keyframes[i] >= min && keyframes[i] <= max)
            {
                bestDist = d;
                best = keyframes[i];
            }
        }

        return best;
    }

    private static double[] Prefix(float[] v)
    {
        var p = new double[v.Length + 1];
        for (int i = 0; i < v.Length; i++)
        {
            p[i + 1] = p[i] + v[i];
        }

        return p;
    }

    /// <summary>Percentile rank 0..1 with ties averaged.</summary>
    internal static float[] Ranks(float[] v)
    {
        int n = v.Length;
        var idx = Enumerable.Range(0, n).ToArray();
        Array.Sort(idx, (x, y) => v[x].CompareTo(v[y]));
        var r = new float[n];
        int i = 0;
        while (i < n)
        {
            int j = i;
            while (j + 1 < n && v[idx[j + 1]] == v[idx[i]])
            {
                j++;
            }

            float rank = n == 1 ? 0.5f : (float)((i + j) / 2.0 / (n - 1));
            for (int k = i; k <= j; k++)
            {
                r[idx[k]] = rank;
            }

            i = j + 1;
        }

        return r;
    }

    private static float[] Smooth(float[] v, int radius)
    {
        var p = new double[v.Length + 1];
        for (int i = 0; i < v.Length; i++)
        {
            p[i + 1] = p[i] + v[i];
        }

        var r = new float[v.Length];
        for (int i = 0; i < v.Length; i++)
        {
            int a = Math.Max(0, i - radius), b = Math.Min(v.Length, i + radius + 1);
            r[i] = (float)((p[b] - p[a]) / (b - a));
        }

        return r;
    }

    private static double Variance(float[] v)
    {
        if (v.Length == 0)
        {
            return 0;
        }

        double mean = v.Average(x => (double)x);
        return v.Average(x => (x - mean) * (x - mean));
    }

    [GeneratedRegex(@"credit|end\s*titles?|ending", RegexOptions.IgnoreCase)]
    private static partial Regex CreditsRegex();
}
