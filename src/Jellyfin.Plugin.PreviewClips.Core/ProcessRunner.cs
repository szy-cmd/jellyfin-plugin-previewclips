using System.Diagnostics;
using System.Text;

namespace Jellyfin.Plugin.PreviewClips.Core;

/// <summary>Runs ffmpeg/ffprobe with argument lists (no shell quoting issues), cancellable.</summary>
public static class ProcessRunner
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr);

    /// <param name="onStdOutLine">Optional streaming consumer; when set, StdOut in the result is empty.</param>
    public static async Task<Result> RunAsync(
        string exe,
        IEnumerable<string> args,
        CancellationToken ct,
        Action<string>? onStdOutLine = null,
        bool lowPriority = true)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.Start();
        if (lowPriority)
        {
            try
            {
                p.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception)
            {
                // Not fatal (e.g. not permitted on this platform).
            }
        }

        var outTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await p.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                if (onStdOutLine is not null)
                {
                    onStdOutLine(line);
                }
                else
                {
                    stdout.AppendLine(line);
                }
            }
        }, ct);
        var errTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await p.StandardError.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                // Keep only the tail: ffmpeg can be chatty.
                if (stderr.Length > 64_000)
                {
                    stderr.Remove(0, 32_000);
                }

                stderr.AppendLine(line);
            }
        }, ct);

        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(entireProcessTree: true);

                // Wait until it has really exited, so the files it was writing are closed before callers clean up.
                p.WaitForExit(10_000);
            }
            catch (Exception)
            {
                // already gone
            }

            throw;
        }

        return new Result(p.ExitCode, stdout.ToString(), stderr.ToString());
    }
}
