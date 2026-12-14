namespace Jellyfin.Plugin.PreviewClips.Core;

/// <summary>A time range in seconds.</summary>
public readonly record struct TimeRange(double Start, double End)
{
    public double Length => End - Start;

    public bool Overlaps(double start, double end) => start < End && end > Start;
}

/// <summary>One piece of the clip.</summary>
public sealed record ClipSegment(double Start, double Length)
{
    public double End => Start + Length;

    /// <summary>Planner score 0..1 (informational; 0 for manual segments).</summary>
    public double Score { get; init; }
}

/// <summary>Settings that drive planning and rendering (resolved: global + per-movie override).</summary>
public sealed record ClipSettings
{
    public double ClipLengthSeconds { get; init; } = 30;

    public int SegmentCount { get; init; } = 3;

    public double SkipStartSeconds { get; init; } = 180;

    public double SpoilerLimitPercent { get; init; } = 45;

    public bool SkipCredits { get; init; } = true;

    public bool SkipIntroSegments { get; init; } = true;

    public double MinGapSeconds { get; init; } = 60;

    public int OutputHeight { get; init; } = 720;

    /// <summary>x264 CRF.</summary>
    public int Crf { get; init; } = 23;

    public int AudioBitrateKbps { get; init; } = 128;

    public bool NormalizeLoudness { get; init; } = true;

    public double FadeSeconds { get; init; } = 0.3;

    /// <summary>Cut away black bars baked into the picture (letterbox/pillarbox).</summary>
    public bool CropBlackBars { get; init; } = true;

    /// <summary>Video encoder: "libx264" (CPU) or "h264_nvenc" (NVIDIA GPU).</summary>
    public string VideoEncoder { get; init; } = "libx264";

    /// <summary>ISO 639-2 audio language to prefer (e.g. "eng", "jpn"); empty = default track.</summary>
    public string PreferredAudioLanguage { get; init; } = string.Empty;

    /// <summary>How much sound counts when choosing between candidate moments (0 = pace only).</summary>
    public double SoundWeight { get; init; } = 0.25;

    public double SegmentLength => ClipLengthSeconds / Math.Max(1, SegmentCount);
}

/// <summary>Facts about the source file (from ffprobe and/or Jellyfin).</summary>
/// <summary>A crop rectangle in source pixels (the picture without black bars).</summary>
public sealed record CropBox(int Width, int Height, int X, int Y);

public sealed record SourceInfo
{
    public required string Path { get; init; }

    public double DurationSeconds { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>Pixel shape (sample aspect ratio); 1 for square pixels, e.g. 1.185 for a 16:9 NTSC DVD.</summary>
    public double SampleAspect { get; init; } = 1;

    /// <summary>True for PQ/HLG sources that need tone-mapping to SDR.</summary>
    public bool IsHdr { get; init; }

    /// <summary>Absolute ffmpeg stream index of the audio track to use, or -1 for none.</summary>
    public int AudioStreamIndex { get; init; } = -1;

    /// <summary>True when that track is the file's own default (so no language choice was needed).</summary>
    public bool AudioIsDefault { get; init; } = true;

    /// <summary>Language tag of that track ("jpn"), or empty when the file doesn't say.</summary>
    public string AudioLanguage { get; init; } = string.Empty;

    public List<Chapter> Chapters { get; init; } = [];
}

public sealed record Chapter(double Start, string Name);

/// <summary>Ranges the planner must not sample from, plus where credits start.</summary>
public sealed record Exclusions
{
    /// <summary>End of the intro (Intro media segment), or null.</summary>
    public double? IntroEnd { get; init; }

    /// <summary>Start of credits (Outro media segment / chapter / EDL), or null if unknown.</summary>
    public double? CreditsStart { get; init; }

    /// <summary>Extra ranges to avoid (recaps, previews, commercials...).</summary>
    public List<TimeRange> Ranges { get; init; } = [];
}

/// <summary>Per-movie analysis results. Cached as JSON keyed by source size + mtime.</summary>
public sealed class MovieSignals
{
    public int Version { get; set; } = SignalExtractor.SignalVersion;

    public double DurationSeconds { get; set; }

    /// <summary>Trickplay thumbnail interval in seconds (0 when no trickplay).</summary>
    public double ThumbIntervalSeconds { get; set; }

    /// <summary>Mean luma 0..255 per thumbnail.</summary>
    public float[] ThumbLuma { get; set; } = [];

    /// <summary>Mean saturation (0..~128) per thumbnail.</summary>
    public float[] ThumbSaturation { get; set; } = [];

    /// <summary>Visual change vs the previous thumbnail (scdet score 0..100).</summary>
    public float[] ThumbChange { get; set; } = [];

    /// <summary>Video keyframe timestamps (seconds); dense keyframes ≈ many cuts.</summary>
    public float[] Keyframes { get; set; } = [];

    /// <summary>Audio RMS level in dBFS per second (float.NegativeInfinity stored as -120).</summary>
    public float[] LoudnessDb { get; set; } = [];
}

/// <summary>Planner output: chosen segments plus the per-second score curve for the UI.</summary>
public sealed record ClipPlan(
    IReadOnlyList<ClipSegment> Segments,
    TimeRange AllowedRange,
    float[] ScorePerSecond,
    IReadOnlyList<string> Notes);
