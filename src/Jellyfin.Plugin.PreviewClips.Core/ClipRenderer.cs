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
        string fingerprint)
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
        string scale = $"scale=w='min({boxW},iw)':h='min({boxH},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2";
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

        args.AddRange(
        [
            "-c:v", "libx264", "-preset", "medium", "-crf", settings.Crf.ToString(inv),
            "-profile:v", "high", "-level:v", "4.1", "-pix_fmt", "yuv420p",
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
        IProgress<double>? progress = null)
    {
        var args = BuildArguments(source, segments, settings, outputPath, fingerprint);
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
