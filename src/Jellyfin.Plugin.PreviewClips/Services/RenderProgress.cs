namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>How far the clip being rendered right now has got, for the Movies page.</summary>
public static class RenderProgress
{
    private static (Guid Id, double Fraction)? _current;

    public static (Guid Id, double Fraction)? Current => _current;

    public static void Set(Guid id, double fraction) => _current = (id, Math.Round(fraction, 3));

    public static void Clear() => _current = null;
}
