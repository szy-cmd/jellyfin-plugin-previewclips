// Dev tool: analyse + plan + render one movie without Jellyfin.
//   previewclips <movie file> --out <dir> [--quick] [--credits 6076] [--intro-end 90]
//                [--length 30] [--segments 4] [--spoiler 45] [--height 720] [--crf 23]
//                [--interval 10] [--plan-only] [--tag name]
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.PreviewClips.Core;

var inv = CultureInfo.InvariantCulture;
if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine("usage: previewclips <movie file> --out <dir> [--quick] [--credits s] [--intro-end s] [--length s] [--segments n] [--spoiler %] [--height px] [--crf n] [--interval s] [--plan-only] [--tag name]");
    return 2;
}

string input = args[0];
string Opt(string name, string def)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
}

bool Flag(string name) => args.Contains(name);

string jfDir = Opt("--jellyfin", @"C:\Program Files\Jellyfin\Server");
string outDir = Opt("--out", Path.Combine(Environment.CurrentDirectory, "test-output"));
Directory.CreateDirectory(outDir);
string baseName = Path.GetFileNameWithoutExtension(input);
string tag = Opt("--tag", Flag("--quick") ? "quick" : Flag("--finalists") ? "finalists" : "full");
bool lightTier = Flag("--quick") || Flag("--finalists");

var settings = new ClipSettings
{
    ClipLengthSeconds = double.Parse(Opt("--length", "30"), inv),
    SegmentCount = int.Parse(Opt("--segments", "3"), inv),
    SpoilerLimitPercent = double.Parse(Opt("--spoiler", "45"), inv),
    OutputHeight = int.Parse(Opt("--height", "720"), inv),
    Crf = int.Parse(Opt("--crf", "23"), inv),
    PreferredAudioLanguage = Opt("--lang", string.Empty),
};
string? db = args.Contains("--db") ? Opt("--db", "") : null;
string? itemId = args.Contains("--item") ? Opt("--item", "") : null;
var exclusions = new Exclusions
{
    CreditsStart = args.Contains("--credits") ? double.Parse(Opt("--credits", "0"), inv) : null,
    IntroEnd = args.Contains("--intro-end") ? double.Parse(Opt("--intro-end", "0"), inv) : null,
};

if (db is not null && itemId is not null)
{
    var (intro, credits) = JellyfinDb.Segments(db, itemId);
    exclusions = exclusions with { IntroEnd = exclusions.IntroEnd ?? intro, CreditsStart = exclusions.CreditsStart ?? credits };
}

var extractor = new SignalExtractor(Path.Combine(jfDir, "ffmpeg.exe"), Path.Combine(jfDir, "ffprobe.exe"));
var sw = Stopwatch.StartNew();
void Log(string msg) => Console.WriteLine($"[{sw.Elapsed.TotalSeconds,6:0.0}s] {msg}");

var source = await extractor.ProbeAsync(input, settings.PreferredAudioLanguage, CancellationToken.None);
Log($"probe: {source.DurationSeconds:0}s {source.Width}x{source.Height} hdr={source.IsHdr} audio=#{source.AudioStreamIndex} chapters={source.Chapters.Count}");
exclusions = exclusions with { CreditsStart = exclusions.CreditsStart ?? SegmentPlanner.CreditsFromChapters(source.Chapters, source.DurationSeconds) };

// Signals are cached next to the output so re-planning is instant.
string cachePath = Path.Combine(outDir, baseName + ".signals.json");
MovieSignals signals;
if (File.Exists(cachePath))
{
    signals = JsonSerializer.Deserialize<MovieSignals>(File.ReadAllText(cachePath))!;
    Log("signals: from cache");
}
else
{
    signals = new MovieSignals { DurationSeconds = source.DurationSeconds };
    var tp = SignalExtractor.FindTrickplayFolder(Path.Combine(Path.GetDirectoryName(input)!, baseName + ".trickplay"));
    if (tp is { } t)
    {
        double interval = double.Parse(Opt("--interval", "10"), inv);
        int count = (int)Math.Ceiling(source.DurationSeconds / interval);
        await extractor.ExtractTrickplayAsync(signals, t.Dir, t.TilesX, t.TilesY, interval, count, CancellationToken.None);
        Log($"trickplay: {signals.ThumbLuma.Length} thumbnails ({Path.GetFileName(t.Dir)})");
    }
    else
    {
        Log("trickplay: none found");
    }

    if (db is not null && JellyfinDb.Keyframes(db, itemId!) is { Count: > 0 } kfs)
    {
        SignalExtractor.SetKeyframes(signals, kfs);
        Log($"keyframes: {signals.Keyframes.Length} (Jellyfin database)");
    }
    else if (input.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
    {
        try
        {
            var kf = Jellyfin.MediaEncoding.Keyframes.Matroska.MatroskaKeyframeExtractor.GetKeyframeData(input);
            SignalExtractor.SetKeyframes(signals, kf.KeyframeTicks.Select(t => t / 10_000_000.0));
            Log($"keyframes: {signals.Keyframes.Length} (MKV cues)");
        }
        catch (Exception ex)
        {
            Log($"keyframes: unavailable ({ex.GetType().Name})");
        }
    }

    File.WriteAllText(cachePath, JsonSerializer.Serialize(signals));
}

if (!lightTier && signals.LoudnessDb.Length == 0)
{
    await extractor.ExtractLoudnessAsync(signals, source, CancellationToken.None);
    Log($"loudness: {signals.LoudnessDb.Length} s");
    File.WriteAllText(cachePath, JsonSerializer.Serialize(signals));
}

var planSignals = signals;
if (lightTier)
{
    // Quick tier = ignore audio even if it is cached.
    planSignals = new MovieSignals
    {
        DurationSeconds = signals.DurationSeconds,
        ThumbIntervalSeconds = signals.ThumbIntervalSeconds,
        ThumbLuma = signals.ThumbLuma,
        ThumbSaturation = signals.ThumbSaturation,
        ThumbChange = signals.ThumbChange,
        Keyframes = signals.Keyframes,
    };
}

var planWatch = Stopwatch.StartNew();
Dictionary<double, float>? finalistSound = null;
if (Flag("--finalists"))
{
    var windows = SegmentPlanner.CandidateWindows(planSignals, settings, exclusions);
    var fw = Stopwatch.StartNew();
    var levels = await extractor.MeasureWindowLoudnessAsync(source, windows, CancellationToken.None);
    finalistSound = windows.Select((w, i) => (w.Start, levels[i])).ToDictionary(x => x.Start, x => x.Item2);
    Log($"finalists: sound of {windows.Count} candidate windows in {fw.Elapsed.TotalSeconds:0.0}s");
}

var plan = SegmentPlanner.Plan(planSignals, settings, exclusions, finalistSound);
Log($"plan ({planWatch.Elapsed.TotalMilliseconds:0} ms): allowed {Fmt(plan.AllowedRange.Start)}–{Fmt(plan.AllowedRange.End)}, credits={(exclusions.CreditsStart is { } c ? Fmt(c) : "?")}");
foreach (var s in plan.Segments)
{
    Console.WriteLine($"           {Fmt(s.Start)}  {s.Length:0.0}s  score {s.Score:0.00}");
}

foreach (var n in plan.Notes)
{
    Console.WriteLine($"           note: {n}");
}

File.WriteAllText(
    Path.Combine(outDir, $"{baseName}.{tag}.plan.json"),
    JsonSerializer.Serialize(new { plan.Segments, plan.AllowedRange, plan.Notes, exclusions, DurationSeconds = source.DurationSeconds, ScoreStep = 5, Score = Downsample(plan.ScorePerSecond, 5), Components = SegmentPlanner.ScoreComponents(planSignals, plan.ScorePerSecond.Length).ToDictionary(c => c.Name, c => Downsample(c.Values, 5)) }, new JsonSerializerOptions { WriteIndented = true }));

if (!Flag("--plan-only"))
{
    string output = Path.Combine(outDir, $"{baseName}.{tag}-trailer.mp4");
    var renderer = new ClipRenderer(Path.Combine(jfDir, "ffmpeg.exe"));
    var rw = Stopwatch.StartNew();
    await renderer.RenderAsync(source, plan.Segments, settings, output, "cli", CancellationToken.None);
    Log($"render: {rw.Elapsed.TotalSeconds:0.0}s → {new FileInfo(output).Length / 1048576.0:0.00} MB  {output}");
}

return 0;

static float[] Downsample(float[] v, int step) => Enumerable.Range(0, (v.Length + step - 1) / step).Select(i => (float)Math.Round(v.Skip(i * step).Take(step).Average(), 3)).ToArray();

static string Fmt(double s) => TimeSpan.FromSeconds(s).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
