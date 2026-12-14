using System.Globalization;
using Jellyfin.Plugin.PreviewClips.Core;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.MediaEncoding;

namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>
/// Sharp frames and short draft previews of a moment, for the editor's stage. Finished results are kept in memory
/// (a few MB each) so moving back and forth between moments is instant.
/// </summary>
/// <remarks>
/// Speed: on 4K HDR sources the slow part is the HDR-to-SDR conversion, not decoding. When the server uses an NVIDIA
/// card, frames are decoded and scaled down on the card first and only the small picture is tone-mapped on the CPU
/// (measured: a 20 s preview of a 4K HDR film in about 2 s instead of 9 to 11 s). Other servers use the old path.
/// A request that is abandoned (the editor moved on) stops its ffmpeg as soon as nobody is waiting for it, and a
/// cancelled or failed result is never cached.
/// </remarks>
public sealed class PreviewService
{
    private const string Tonemap = "setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc,"
        + "tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p,";

    private const int MaxEntries = 120;
    private readonly IMediaEncoder _encoder;
    private readonly ClipService _clips;
    private readonly object _lock = new();
    private readonly Dictionary<string, byte[]> _done = new();
    private readonly Queue<string> _order = new();
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly SemaphoreSlim _encodeGate = new(1, 1);
    private bool _cudaFailed;

    public PreviewService(IMediaEncoder encoder, ClipService clips)
    {
        _encoder = encoder;
        _clips = clips;
    }

    private bool UseCuda => !_cudaFailed && _clips.UseGpu;

    /// <summary>A 960 px JPEG of the frame at <paramref name="seconds"/>.</summary>
    public Task<byte[]> FrameAsync(Movie movie, double seconds, CancellationToken ct)
        => GetAsync($"f|{movie.Id}|{seconds:0.0}", async token =>
        {
            var src = await _clips.SourceAsync(movie, token).ConfigureAwait(false);
            string tm = src.IsHdr ? Tonemap : string.Empty;
            var tail = new[] { "-frames:v", "1", "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "3", "-" };
            var variants = new List<List<string>>();
            if (UseCuda)
            {
                variants.Add([.. Cuda(), "-v", "error", "-ss", F(seconds), "-i", movie.Path, "-vf", CudaScale("960:-2", src.IsHdr) + tm + "format=yuvj420p", .. tail]);
            }

            variants.Add(["-hwaccel", "auto", "-v", "error", "-ss", F(seconds), "-i", movie.Path, "-vf", tm + "scale=960:-2", .. tail]);
            variants.Add(["-v", "error", "-ss", F(seconds), "-i", movie.Path, "-vf", tm + "scale=960:-2", .. tail]);
            return await RunVariantsAsync(variants, null, token).ConfigureAwait(false);
        }, ct);

    /// <summary>A 540p draft MP4 of one moment, encoded as fast as possible.</summary>
    public Task<byte[]> MomentAsync(Movie movie, double start, double length, CancellationToken ct)
        => GetAsync($"m|{movie.Id}|{start:0.0}|{length:0.0}", async token =>
        {
            var src = await _clips.SourceAsync(movie, token).ConfigureAwait(false);
            string tm = src.IsHdr ? Tonemap : string.Empty;
            string tmp = Path.Combine(Path.GetTempPath(), "previewclips-" + Guid.NewGuid().ToString("N") + ".mp4");
            string audio = src.AudioStreamIndex >= 0 ? $"0:{src.AudioStreamIndex.ToString(CultureInfo.InvariantCulture)}" : "0:a:0?";
            var input = new[] { "-v", "error", "-y", "-ss", F(start), "-t", F(Math.Clamp(length, 1, 30)), "-i", movie.Path, "-map", "0:v:0", "-map", audio };
            var output = new[] { "-c:v", "libx264", "-preset", "ultrafast", "-crf", "26", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart", tmp };
            var variants = new List<List<string>>();
            if (UseCuda)
            {
                variants.Add([.. Cuda(), .. input, "-vf", CudaScale("-2:540", src.IsHdr) + tm + "format=yuv420p", .. output]);
            }

            variants.Add(["-hwaccel", "auto", .. input, "-vf", tm + "scale=-2:540,format=yuv420p", .. output]);
            variants.Add([.. input, "-vf", tm + "scale=-2:540,format=yuv420p", .. output]);

            await _encodeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await RunVariantsAsync(variants, tmp, token).ConfigureAwait(false);
                return await File.ReadAllBytesAsync(tmp, token).ConfigureAwait(false);
            }
            finally
            {
                _encodeGate.Release();
                try
                {
                    File.Delete(tmp);
                }
                catch (IOException)
                {
                }
            }
        }, ct);

    private static string[] Cuda() => ["-init_hw_device", "cuda=cu:0", "-hwaccel", "cuda", "-hwaccel_output_format", "cuda"];

    /// <summary>Scale on the card, then bring the small picture back for tone-mapping/encoding on the CPU.</summary>
    private static string CudaScale(string size, bool hdr)
    {
        var wh = size.Split(':');
        string fmt = hdr ? "p010le" : "nv12";
        return $"scale_cuda=w={wh[0]}:h={wh[1]}:format={fmt},hwdownload,format={fmt},";
    }

    private async Task<byte[]> RunVariantsAsync(List<List<string>> variants, string? outFile, CancellationToken ct)
    {
        string lastError = string.Empty;
        for (int i = 0; i < variants.Count; i++)
        {
            var r = await RunBinaryAsync(variants[i], ct).ConfigureAwait(false);
            if (r.ExitCode == 0 && (outFile is null ? r.Bytes.Length > 0 : File.Exists(outFile) && new FileInfo(outFile).Length > 0))
            {
                return r.Bytes;
            }

            lastError = r.Error;
            if (i == 0 && variants[i].Contains("cuda"))
            {
                // Card can't decode this file (codec, driver): don't try it again until the server restarts.
                _cudaFailed = true;
            }
        }

        throw new InvalidOperationException("ffmpeg failed: " + SignalExtractor.Tail(lastError));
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
                p.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }

        return (p.ExitCode, ms.ToArray(), await err.ConfigureAwait(false));
    }

    /// <summary>
    /// Returns a finished result from memory, or joins/starts the work for <paramref name="key"/>. The work runs on its
    /// own token, cancelled only when every request waiting for it has gone; only successful results are kept.
    /// </summary>
    private async Task<byte[]> GetAsync(string key, Func<CancellationToken, Task<byte[]>> make, CancellationToken ct)
    {
        Pending entry;
        lock (_lock)
        {
            if (_done.TryGetValue(key, out var hit))
            {
                return hit;
            }

            if (!_pending.TryGetValue(key, out entry!))
            {
                var cts = new CancellationTokenSource();
                entry = new Pending(cts);
                entry.Work = Task.Run(() => make(cts.Token), CancellationToken.None);
                _pending[key] = entry;
                _ = entry.Work.ContinueWith(t => Finish(key, entry, t), TaskScheduler.Default);
            }

            entry.Waiters++;
        }

        try
        {
            return await entry.Work.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock)
            {
                entry.Waiters--;
                if (entry.Waiters == 0 && !entry.Work.IsCompleted)
                {
                    entry.Cts.Cancel();
                    _pending.Remove(key);
                }
            }
        }
    }

    private void Finish(string key, Pending entry, Task<byte[]> t)
    {
        lock (_lock)
        {
            if (_pending.TryGetValue(key, out var e) && ReferenceEquals(e, entry))
            {
                _pending.Remove(key);
            }

            if (t.IsCompletedSuccessfully && !_done.ContainsKey(key))
            {
                _done[key] = t.Result;
                _order.Enqueue(key);
                while (_order.Count > MaxEntries && _order.TryDequeue(out var old))
                {
                    _done.Remove(old);
                }
            }
        }

        entry.Cts.Dispose();
    }

    private static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private sealed class Pending
    {
        public Pending(CancellationTokenSource cts) => Cts = cts;

        public CancellationTokenSource Cts { get; }

        public Task<byte[]> Work { get; set; } = Task.FromResult(Array.Empty<byte>());

        public int Waiters { get; set; }
    }
}
