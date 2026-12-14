using Jellyfin.Plugin.PreviewClips.Core;
using Xunit;

namespace Jellyfin.Plugin.PreviewClips.Tests;

public class ClipRendererTests
{
    private static readonly SourceInfo Uhd = new() { Path = "in.mkv", DurationSeconds = 6000, Width = 3840, Height = 2160, AudioStreamIndex = 1 };
    private static readonly ClipSegment[] Segs = [new(600, 10), new(1200, 10)];

    private static string Args(ClipSettings s, CropBox? crop = null)
        => string.Join(' ', ClipRenderer.BuildArguments(Uhd, Segs, s, "out.mp4", "fp", crop));

    [Fact]
    public void Cpu_uses_x264_with_level_for_the_size()
    {
        Assert.Contains("-c:v libx264", Args(new ClipSettings { OutputHeight = 1080 }));
        Assert.Contains("-level:v 4.1", Args(new ClipSettings { OutputHeight = 1080 }));
        Assert.Contains("-level:v 5.1", Args(new ClipSettings { OutputHeight = 2160 }));
    }

    [Fact]
    public void Gpu_uses_nvenc_constant_quality()
    {
        var a = Args(new ClipSettings { VideoEncoder = "h264_nvenc", Crf = 23 });
        Assert.Contains("-c:v h264_nvenc", a);
        Assert.Contains("-cq 27", a);
        Assert.DoesNotContain("libx264", a);
    }

    [Fact]
    public void Crop_comes_before_scaling()
    {
        var a = Args(new ClipSettings(), new CropBox(3840, 1600, 0, 280));
        Assert.Contains("crop=3840:1600:0:280,scale=", a);
        Assert.DoesNotContain("crop=", Args(new ClipSettings()));
    }

    [Fact]
    public void Side_bars_are_cropped_using_the_widest_picture()
    {
        // 4:3 picture pillarboxed in 1920x1080; one darker sample reads narrower.
        var samples = new[] { new CropBox(1440, 1080, 240, 0), new CropBox(1400, 1080, 260, 0), new CropBox(1440, 1080, 240, 0) };
        Assert.Equal(new CropBox(1440, 1080, 240, 0), ClipRenderer.CropFromSamples(1920, 1080, samples, 3));
    }

    [Fact]
    public void Top_bars_use_the_tallest_picture_and_full_width_is_kept()
    {
        // IMAX-style film: some samples 2.39, one full height. Nothing may be cut.
        var samples = new[] { new CropBox(3840, 1600, 0, 280), new CropBox(3840, 2076, 0, 42), new CropBox(3830, 1600, 4, 280) };
        Assert.Equal(new CropBox(3840, 2076, 0, 42), ClipRenderer.CropFromSamples(3840, 2160, samples, 3));
    }

    [Fact]
    public void No_crop_without_real_bars_or_enough_samples()
    {
        Assert.Null(ClipRenderer.CropFromSamples(1920, 1080, [new CropBox(1916, 1076, 2, 2), new CropBox(1916, 1076, 2, 2), new CropBox(1916, 1076, 2, 2)], 3));
        Assert.Null(ClipRenderer.CropFromSamples(1920, 1080, [new CropBox(1440, 1080, 240, 0)], 3));
        Assert.Null(ClipRenderer.CropFromSamples(1920, 1080, [new CropBox(400, 300, 760, 390), new CropBox(400, 300, 760, 390), new CropBox(400, 300, 760, 390)], 3));
    }

    [Fact]
    public void Parses_the_last_cropdetect_line_and_ignores_black_frames()
    {
        Assert.Equal(new CropBox(1440, 1080, 240, 0), ClipRenderer.ParseCropDetect("x crop=1920:1080:0:0\n y crop=1440:1080:240:0"));
        Assert.Null(ClipRenderer.ParseCropDetect("crop=-1904:-1072:1912:1080"));
        Assert.Null(ClipRenderer.ParseCropDetect("nothing"));
    }

    [Fact]
    public void Non_square_pixels_are_squared_before_scaling()
    {
        var dvd = Uhd with { Width = 720, Height = 480, SampleAspect = 32.0 / 27 };
        var a = string.Join(' ', ClipRenderer.BuildArguments(dvd, Segs, new ClipSettings(), "out.mp4", "fp"));
        Assert.Contains("scale=w='trunc(iw*sar/2)*2':h=ih,setsar=1,scale=", a);
        Assert.DoesNotContain("iw*sar", Args(new ClipSettings()));
        Assert.Equal(32.0 / 27, Core.SignalExtractor.ParseRatio("32:27"), 6);
        Assert.Equal(1, Core.SignalExtractor.ParseRatio("0:1"));
    }

    [Fact]
    public void Audio_language_tags_match_english()
    {
        Assert.True(Core.SignalExtractor.LanguageMatches("eng", "eng"));
        Assert.True(Core.SignalExtractor.LanguageMatches("en", "eng"));
        Assert.False(Core.SignalExtractor.LanguageMatches("ita", "eng"));
        Assert.False(Core.SignalExtractor.LanguageMatches("", "eng"));
        Assert.False(Core.SignalExtractor.LanguageMatches("und", "eng"));
    }

    [Theory]
    [InlineData("AKIRA", "Japan", "jpn")]                                   // Latin title, Japanese production
    [InlineData("\u5287\u5834\u7248 \u30C1\u30A7\u30F3\u30BD\u30FC\u30DE\u30F3", "Japan", "jpn")]    // kana in the title
    [InlineData("The Film", "United States|Mexico|Hong Kong", "eng")]     // first known country wins
    [InlineData("\uAE30\uC0DD\uCDA9", "", "kor")]                          // Hangul
    [InlineData("Le Film", "France", "fra")]
    [InlineData("Untitled", "", null)]
    public void Original_language_comes_from_title_script_then_country(string title, string countries, string? expected)
        => Assert.Equal(expected, OriginalLanguage.Guess(title, countries.Split('|', StringSplitOptions.RemoveEmptyEntries)));

    [Theory]
    [InlineData("Same Title", "Same Title", "Germany|United States", "eng")]   // co-production listing Germany first
    [InlineData("Same Title", "Same Title", "France|United Kingdom", "eng")]
    [InlineData("L'Original", "The Original", "France", "fra")]               // translated title: country decides
    [InlineData("AKIRA", "Akira", "Japan", "jpn")]                            // same title, but no English country
    public void Same_title_and_an_english_country_means_english(string original, string title, string countries, string expected)
        => Assert.Equal(expected, OriginalLanguage.Guess(original, countries.Split('|'), title));
}
