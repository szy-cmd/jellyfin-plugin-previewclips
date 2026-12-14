using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.PreviewClips.Core;

/// <summary>Renders segments into one browser-friendly H.264/AAC MP4 with Jellyfin's ffmpeg.</summary>
public sealed class ClipRenderer
{
    /// <summary>Tag written into the MP4 "comment" so we only ever replace/delete our own files.</summary>
    public const string OwnershipTag = "PreviewClips";

    private readonly string _ffmpeg;

    public ClipRenderer(string ffmpegPath) => _ffmpeg = ffmpegPath;

    /// <summary>Builds the ffmpeg argument list (exposed for tests and logging).</summary>
    public static List<string> BuildArguments(
        SourceInfo source,
        IReadOnlyList<ClipSegment> segments,
        ClipSettings settings,
        string outputPath,
        string fingerprint,
        CropBox? crop = null)
    {
        if (segments.Count == 0)
        {
            throw new ArgumentException("No segments to render.", nameof(segments));
        }

        var inv = CultureInfo.InvariantCulture;
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" };
        foreach (var seg in segments)
        {
            args.AddRange(["-ss", seg.Start.ToString("0.###", inv), "-t", seg.Length.ToString("0.###", inv), "-i", source.Path]);
        }

        // Fit inside a 16:9 box of the chosen height; never upscale.
        int boxH = Math.Min(settings.OutputHeight, source.Height > 0 ? source.Height : settings.OutputHeight);
        int boxW = (int)Math.Round(boxH * 16 / 9.0 / 2) * 2;
        // Non-square pixels (DVD rips): crop in source pixels, then stretch to square pixels before fitting the box.
        string square = Math.Abs(source.SampleAspect - 1) > 0.01 ? "scale=w='trunc(iw*sar/2)*2':h=ih,setsar=1," : string.Empty;
        string scale = (crop is null ? string.Empty : $"crop={crop.Width}:{crop.Height}:{crop.X}:{crop.Y},") + square
            + $"scale=w='min({boxW},iw)':h='min({boxH},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2";
        string tonemap = source.IsHdr
            ? "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,"
              + "tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p,"
            : string.Empty;
        bool audio = source.AudioStreamIndex >= 0;
        double fade = Math.Max(0, Math.Min(settings.FadeSeconds, segments.Min(s => s.Length) / 3));

        var fc = new StringBuilder();
        for (int i = 0; i < segments.Count; i++)
        {
            double len = segments[i].Length;
            string fadeV = fade > 0
                ? string.Format(inv, ",fade=t=in:st=0:d={0:0.###},fade=t=out:st={1:0.###}:d={0:0.###}", fade, len - fade)
                : string.Empty;
            fc.Append(inv, $"[{i}:v:0]{scale},{tonemap}setsar=1,format=yuv420p,setpts=PTS-STARTPTS{fadeV}[v{i}];");
            if (audio)
            {
                string fadeA = fade > 0
                    ? string.Format(inv, ",afade=t=in:st=0:d={0:0.###},afade=t=out:st={1:0.###}:d={0:0.###}", fade, len - fade)
                    : string.Empty;
                // Pad/trim to exactly the segment length so audio and video stay aligned across the concat.
                fc.Append(inv, $"[{i}:{source.AudioStreamIndex}]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,asetpts=PTS-STARTPTS,apad,atrim=0:{len:0.###}{fadeA}[a{i}];");
            }
        }

        for (int i = 0; i < segments.Count; i++)
        {
            fc.Append(audio ? $"[v{i}][a{i}]" : $"[v{i}]");
        }

        fc.Append(CultureInfo.InvariantCulture, $"concat=n={segments.Count}:v=1:a={(audio ? 1 : 0)}[v]");
        if (audio)
        {
            fc.Append("[acat]");
            fc.Append(settings.NormalizeLoudness ? ";[acat]loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000[a]" : ";[acat]anull[a]");
        }

        args.AddRange(["-filter_complex", fc.ToString(), "-map", "[v]"]);
        if (audio)
        {
            args.AddRange(["-map", "[a]", "-c:a", "aac", "-b:a", $"{settings.AudioBitrateKbps}k", "-ac", "2"]);
        }

        if (settings.VideoEncoder == "h264_nvenc")
        {
            // NVENC needs a CQ about 4 above x264's CRF for the same quality (measured with SSIM) and size.
            args.AddRange(["-c:v", "h264_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", (settings.Crf + 4).ToString(inv), "-b:v", "0", "-profile:v", "high"]);
        }
        else
        {
            // Level 4.1 covers up to 1080p; 4K needs 5.1.
            args.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", settings.Crf.ToString(inv), "-profile:v", "high", "-level:v", boxH > 1088 ? "5.1" : "4.1"]);
        }

        args.AddRange(
        [
            "-pix_fmt", "yuv420p",
            "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709",
            "-map_metadata", "-1", "-map_chapters", "-1",
            "-metadata", $"comment={OwnershipTag}:{fingerprint}",
            "-movflags", "+faststart",
            "-f", "mp4",
            outputPath,
        ]);
        return args;
    }

    public async Task RenderAsync(
        SourceInfo source,
        IReadOnlyList<ClipSegment> segments,
        ClipSettings settings,
        string outputPath,
        string fingerprint,
        CancellationToken ct,
        IProgress<double>? progress = null,
        CropBox? crop = null)
    {
        var args = BuildArguments(source, segments, settings, outputPath, fingerprint, crop);
        Action<string>? onLine = null;
        if (progress is not null)
        {
            // ffmpeg writes key=value progress blocks to stdout; out_time_us is the position in the output.
            args.InsertRange(args.Count - 1, ["-progress", "pipe:1", "-nostats"]);
            double total = Math.Max(1, segments.Sum(s => s.Length));
            onLine = line =>
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(12), out var us) && us >= 0)
                {
                    progress.Report(Math.Clamp(us / 1_000_000.0 / total, 0, 1));
                }
            };
        }

        var r = await ProcessRunner.RunAsync(_ffmpeg, args, ct, onLine).ConfigureAwait(false);
        if (r.ExitCode != 0 || !File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
        {
            TryDelete(outputPath);
            throw new InvalidOperationException($"ffmpeg render failed ({r.ExitCode}): {SignalExtractor.Tail(r.StdErr)}");
        }
    }

    /// <summary>
    /// Finds black bars (top/bottom and left/right) by sampling the picture at the chosen moments. Returns null when
    /// there are none worth removing. Uses the largest picture seen in each direction, so neither a dark scene nor a
    /// film that switches aspect ratio (IMAX scenes) can make it cut into the image.
    /// </summary>
    public async Task<CropBox?> DetectCropAsync(SourceInfo source, IReadOnlyList<ClipSegment> segments, CancellationToken ct)
    {
        if (source.Width <= 0 || source.Height <= 0)
        {
            return null;
        }

        var inv = CultureInfo.InvariantCulture;
        var samples = new List<CropBox>();
        foreach (var seg in segments)
        {
            foreach (double at in new[] { seg.Start + (seg.Length * 0.1), seg.Start + (seg.Length * 0.5), seg.Start + (seg.Length * 0.85) })
            {
                var args = new List<string>
                {
                    // Keyframes only, a few of them: a fraction of a second even on 4K HEVC.
                    "-hide_banner", "-nostdin", "-skip_frame", "nokey", "-ss", at.ToString("0.###", inv), "-i", source.Path, "-frames:v", "3",
                    "-an", "-sn", "-dn", "-vf", "cropdetect=limit=0.1:round=2:reset=0", "-f", "null", "-",
                };
                var r = await ProcessRunner.RunAsync(_ffmpeg, args, ct).ConfigureAwait(false);
                if (ParseCropDetect(r.StdErr) is { } box)
                {
                    samples.Add(box);
                }
            }
        }

        return CropFromSamples(source.Width, source.Height, samples, Math.Min(3, segments.Count * 3));
    }

    /// <summary>The last "crop=w:h:x:y" cropdetect printed, or null (none, or an all-black frame).</summary>
    public static CropBox? ParseCropDetect(string stderr)
    {
        var m = System.Text.RegularExpressions.Regex.Matches(stderr, @"crop=(\d+):(\d+):(\d+):(\d+)");
        if (m.Count == 0)
        {
            return null;
        }

        var g = m[^1].Groups;
        var inv = CultureInfo.InvariantCulture;
        var box = new CropBox(int.Parse(g[1].Value, inv), int.Parse(g[2].Value, inv), int.Parse(g[3].Value, inv), int.Parse(g[4].Value, inv));
        return box.Width > 0 && box.Height > 0 ? box : null;
    }

    /// <summary>
    /// Combines per-frame detections into one crop: the union of all pictures (widest and tallest seen). Each axis is
    /// only cropped for real bars (at least 2 %), and never below 40 % of the source.
    /// </summary>
    public static CropBox? CropFromSamples(int width, int height, IReadOnlyList<CropBox> samples, int minSamples)
    {
        if (samples.Count < Math.Max(1, minSamples))
        {
            return null;
        }

        int top = samples.Min(b => b.Y), bottom = samples.Max(b => b.Y + b.Height);
        int left = samples.Min(b => b.X), right = samples.Max(b => b.X + b.Width);
        int ch = (bottom - top) / 2 * 2, cw = (right - left) / 2 * 2;

        bool cropV = ch <= height * 0.98 && ch >= height * 0.4;
        bool cropH = cw <= width * 0.98 && cw >= width * 0.4;
        if (!cropV && !cropH)
        {
            return null;
        }

        return new CropBox(
            cropH ? cw : width / 2 * 2,
            cropV ? ch : height / 2 * 2,
            cropH ? left / 2 * 2 : 0,
            cropV ? top : 0);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
