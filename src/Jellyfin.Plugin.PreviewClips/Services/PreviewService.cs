using System.Collections.Concurrent;
using System.Globalization;
using Jellyfin.Plugin.PreviewClips.Core;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.MediaEncoding;

namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>
/// Sharp frames and short draft previews of a moment, for the editor's stage. Results are kept in memory
/// (a few MB each) so moving back and forth between moments is instant.
/// </summary>
public sealed class PreviewService
{
    private const string Tonemap = "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,"
        + "tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p,";

    private const int MaxEntries = 120;
    private readonly IMediaEncoder _encoder;
    private readonly ClipService _clips;
    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _cache = new();
    private readonly ConcurrentQueue<string> _order = new();
    private readonly SemaphoreSlim _encodeGate = new(1, 1);

    public PreviewService(IMediaEncoder encoder, ClipService clips)
    {
        _encoder = encoder;
        _clips = clips;
    }

    /// <summary>A 960 px JPEG of the frame at <paramref name="seconds"/>.</summary>
    public Task<byte[]> FrameAsync(Movie movie, double seconds, CancellationToken ct)
        => Cached($"f|{movie.Id}|{seconds:0.0}", async () =>
        {
            var src = await _clips.SourceAsync(movie, ct).ConfigureAwait(false);
            string vf = (src.IsHdr ? Tonemap : string.Empty) + "scale=960:-2";
            return await RunAsync(["-v", "error", "-ss", F(seconds), "-i", movie.Path, "-frames:v", "1", "-vf", vf, "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "3", "-"], null, ct).ConfigureAwait(false);
        });

    /// <summary>A 540p draft MP4 of one moment, encoded as fast as possible.</summary>
    public Task<byte[]> MomentAsync(Movie movie, double start, double length, CancellationToken ct)
        => Cached($"m|{movie.Id}|{start:0.0}|{length:0.0}", async () =>
        {
            var src = await _clips.SourceAsync(movie, ct).ConfigureAwait(false);
            string vf = (src.IsHdr ? Tonemap : string.Empty) + "scale=-2:540,format=yuv420p";
            string tmp = Path.Combine(Path.GetTempPath(), "previewclips-" + Guid.NewGuid().ToString("N") + ".mp4");
            await _encodeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string audio = src.AudioStreamIndex >= 0 ? $"0:{src.AudioStreamIndex.ToString(CultureInfo.InvariantCulture)}" : "0:a:0?";
                await RunAsync(
                    ["-v", "error", "-y", "-ss", F(start), "-t", F(Math.Clamp(length, 1, 30)), "-i", movie.Path, "-map", "0:v:0", "-map", audio,
                     "-vf", vf, "-c:v", "libx264", "-preset", "ultrafast", "-crf", "26", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart", tmp],
                    tmp,
                    ct).ConfigureAwait(false);
                return await File.ReadAllBytesAsync(tmp, ct).ConfigureAwait(false);
            }
            finally
            {
                _encodeGate.Release();
                File.Delete(tmp);
            }
        });

    private async Task<byte[]> RunAsync(IReadOnlyList<string> args, string? outFile, CancellationToken ct)
    {
        // Hardware decoding when available (much faster on 4K HEVC), plain CPU otherwise.
        foreach (var hw in new[] { true, false })
        {
            var full = hw ? new[] { "-hwaccel", "auto" }.Concat(args).ToList() : args.ToList();
            var r = await RunBinaryAsync(full, ct).ConfigureAwait(false);
            if (r.ExitCode == 0 && (outFile is null ? r.Bytes.Length > 0 : File.Exists(outFile)))
            {
                return r.Bytes;
            }

            if (!hw)
            {
                throw new InvalidOperationException("ffmpeg failed: " + SignalExtractor.Tail(r.Error));
            }
        }

        return [];
    }

    private async Task<(int ExitCode, byte[] Bytes, string Error)> RunBinaryAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(_encoder.EncoderPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = System.Diagnostics.Process.Start(psi)!;
        using var ms = new MemoryStream();
        var copy = p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
        var err = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await Task.WhenAll(copy, err, p.WaitForExitAsync(ct)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }

        return (p.ExitCode, ms.ToArray(), await err.ConfigureAwait(false));
    }

    private Task<byte[]> Cached(string key, Func<Task<byte[]>> make)
    {
        var lazy = _cache.GetOrAdd(key, _ =>
        {
            _order.Enqueue(key);
            return new Lazy<Task<byte[]>>(make);
        });
        while (_order.Count > MaxEntries && _order.TryDequeue(out var old))
        {
            _cache.TryRemove(old, out _);
        }

        var task = lazy.Value;
        if (task.IsFaulted || task.IsCanceled)
        {
            _cache.TryRemove(key, out _);
        }

        return task;
    }

    private static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
}
