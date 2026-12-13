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
}
