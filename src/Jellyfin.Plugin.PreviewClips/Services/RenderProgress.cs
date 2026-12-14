namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>How far the clip being rendered right now has got, for the Movies page and the editor.</summary>
public static class RenderProgress
{
    private static (Guid Id, double Fraction)? _current;

    public static (Guid Id, double Fraction)? Current => _current;

    /// <summary>What the render is doing: "Checking black bars", "Encoding" or "Finishing".</summary>
    public static string? Phase { get; set; }

    /// <summary>When the current movie's render started (UTC).</summary>
    public static DateTime? StartedUtc { get; private set; }

    public static void Set(Guid id, double fraction)
    {
        if (_current?.Id != id)
        {
            StartedUtc = DateTime.UtcNow;
        }

        _current = (id, Math.Round(fraction, 3));
    }

    public static void Clear()
    {
        _current = null;
        Phase = null;
        StartedUtc = null;
    }
}
