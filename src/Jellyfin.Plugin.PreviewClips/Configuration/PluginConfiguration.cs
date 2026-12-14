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
    /// <summary>Library (virtual folder) ids to cover. Empty means nothing is covered yet.</summary>
    public string[] LibraryIds { get; set; } = [];

    /// <summary>After the first Start, new and replaced movies get clips without asking.</summary>
    public bool AutoRenderNew { get; set; } = true;

    /// <summary>Set by the first Start; until then nothing is rendered automatically.</summary>
    public bool FirstBatchStarted { get; set; }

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

    /// <summary>Cut away black bars baked into the picture.</summary>
    public bool CropBlackBars { get; set; } = true;

    /// <summary>
    /// Audio language for clips: "orig" = each film's original language (from Jellyfin's metadata), an ISO 639-2 code
    /// (e.g. "eng") for one language everywhere, or empty to keep each file's default track.
    /// </summary>
    public string ClipAudioLanguage { get; set; } = "orig";

    /// <summary>Use the NVIDIA GPU when Jellyfin's own transcoding is set to NVENC.</summary>
    public bool UseHardwareEncoding { get; set; } = true;

    /// <summary>Maximum renders running at once.</summary>
    public int MaxParallelRenders { get; set; } = 1;

    /// <summary>The settings in the form the clip engine uses.</summary>
    public Core.ClipSettings ToClipSettings() => new()
    {
        ClipLengthSeconds = Math.Clamp(ClipLengthSeconds, 5, 120),
        SegmentCount = Math.Clamp(SegmentCount, 1, 8),
        SkipStartSeconds = Math.Max(0, SkipStartSeconds),
        SpoilerLimitPercent = Math.Clamp(SpoilerLimitPercent, 5, 100),
        SkipCredits = SkipCredits,
        SkipIntroSegments = SkipIntroSegments,
        MinGapSeconds = Math.Max(0, MinGapSeconds),
        OutputHeight = OutputHeight is 480 or 720 or 1080 or 2160 ? OutputHeight : 720,
        Crf = Quality switch { QualityPreset.Small => 27, QualityPreset.High => 20, _ => 23 },
        AudioBitrateKbps = Math.Clamp(AudioBitrateKbps, 64, 320),
        NormalizeLoudness = NormalizeLoudness,
        FadeSeconds = Math.Clamp(FadeSeconds, 0, 2),
        CropBlackBars = CropBlackBars,
    };
}
