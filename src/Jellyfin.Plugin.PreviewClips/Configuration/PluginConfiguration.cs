using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.PreviewClips.Configuration;

/// <summary>Output quality presets (x264 CRF).</summary>
public enum QualityPreset
{
    Small = 0,
    Balanced = 1,
    High = 2,
}

/// <summary>What to do when a movie already has a local trailer the plugin did not make.</summary>
public enum ExistingTrailerMode
{
    /// <summary>Leave the movie alone.</summary>
    SkipMovie = 0,

    /// <summary>Add our clip anyway (it is listed after the existing trailer).</summary>
    AddAlongside = 1,
}

/// <summary>Global settings; defaults follow docs/DESIGN.md section 4.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Library (virtual folder) ids to cover. Empty means "all movie libraries".</summary>
    public string[] LibraryIds { get; set; } = [];

    public int ClipLengthSeconds { get; set; } = 30;

    public int SegmentCount { get; set; } = 3;

    public int SkipStartSeconds { get; set; } = 180;

    /// <summary>Latest point to sample from, as a percentage of runtime (spoiler guard).</summary>
    public int SpoilerLimitPercent { get; set; } = 45;

    public bool SkipCredits { get; set; } = true;

    public bool SkipIntroSegments { get; set; } = true;

    public int MinGapSeconds { get; set; } = 60;

    /// <summary>Output height in pixels (480, 720, 1080). Never upscaled.</summary>
    public int OutputHeight { get; set; } = 720;

    public QualityPreset Quality { get; set; } = QualityPreset.Balanced;

    public int AudioBitrateKbps { get; set; } = 128;

    public bool NormalizeLoudness { get; set; } = true;

    public double FadeSeconds { get; set; } = 0.3;

    public ExistingTrailerMode ExistingTrailers { get; set; } = ExistingTrailerMode.SkipMovie;

    /// <summary>Maximum renders running at once.</summary>
    public int MaxParallelRenders { get; set; } = 1;
}
