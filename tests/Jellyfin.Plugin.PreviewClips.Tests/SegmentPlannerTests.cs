using Jellyfin.Plugin.PreviewClips.Core;

namespace Jellyfin.Plugin.PreviewClips.Tests;

public class SegmentPlannerTests
{
    private static MovieSignals Synthetic(int duration, params (int From, int To)[] loudBursts)
    {
        var loud = Enumerable.Repeat(-30f, duration).ToArray();
        foreach (var (from, to) in loudBursts)
        {
            for (int t = from; t < to; t++)
            {
                loud[t] = -8f;
            }
        }

        return new MovieSignals { DurationSeconds = duration, LoudnessDb = loud };
    }

    [Fact]
    public void Segments_stay_inside_spoiler_safe_range()
    {
        var s = Synthetic(6000, (5000, 5100)); // loud climax well past the spoiler limit
        var settings = new ClipSettings { SpoilerLimitPercent = 40, SkipStartSeconds = 180 };
        var plan = SegmentPlanner.Plan(s, settings, new Exclusions { CreditsStart = 5700 });

        Assert.Equal(3, plan.Segments.Count);
        Assert.All(plan.Segments, seg =>
        {
            Assert.True(seg.Start >= 180);
            Assert.True(seg.End <= 6000 * 0.40 + 0.001);
        });
    }

    [Fact]
    public void Segments_are_ordered_and_respect_min_gap()
    {
        var s = Synthetic(7200, (1000, 1030), (1040, 1070));
        var settings = new ClipSettings { MinGapSeconds = 60 };
        var plan = SegmentPlanner.Plan(s, settings, new Exclusions { CreditsStart = 7000 });

        for (int i = 1; i < plan.Segments.Count; i++)
        {
            Assert.True(plan.Segments[i].Start - plan.Segments[i - 1].End >= 60 - 0.001);
        }
    }

    [Fact]
    public void Picks_loud_moment_within_its_zone()
    {
        var s = Synthetic(7200, (500, 560));
        var plan = SegmentPlanner.Plan(s, new ClipSettings(), new Exclusions { CreditsStart = 7000 });

        Assert.Contains(plan.Segments, seg => seg.Start >= 495 && seg.End <= 565);
    }

    [Fact]
    public void Credits_and_intro_shrink_the_allowed_range()
    {
        var settings = new ClipSettings { SpoilerLimitPercent = 100, SkipStartSeconds = 0 };
        var r = SegmentPlanner.AllowedRange(6000, settings, new Exclusions { IntroEnd = 120, CreditsStart = 5500 });

        Assert.Equal(125, r.Start);
        Assert.Equal(5490, r.End);
    }

    [Fact]
    public void Unknown_credits_fall_back_to_92_percent()
    {
        var settings = new ClipSettings { SpoilerLimitPercent = 100 };
        var r = SegmentPlanner.AllowedRange(6000, settings, new Exclusions());
        Assert.Equal(5520, r.End, 3);
    }

    [Fact]
    public void Short_range_reduces_segment_count_instead_of_overlapping()
    {
        var s = Synthetic(600);
        var settings = new ClipSettings { SegmentCount = 6, ClipLengthSeconds = 100, SkipStartSeconds = 0, SpoilerLimitPercent = 20 };
        var plan = SegmentPlanner.Plan(s, settings, new Exclusions { CreditsStart = 590 });

        Assert.True(plan.Segments.Count < 6);
        for (int i = 1; i < plan.Segments.Count; i++)
        {
            Assert.True(plan.Segments[i].Start >= plan.Segments[i - 1].End);
        }
    }

    [Fact]
    public void Snap_moves_start_to_nearby_keyframe_only()
    {
        float[] kf = [100f, 103.5f, 110f];
        Assert.Equal(103.5, SegmentPlanner.SnapToCut(kf, 104.2, 0, 1000), 3);
        Assert.Equal(106.0, SegmentPlanner.SnapToCut(kf, 106.0, 0, 1000), 3); // nothing within 2 s
    }

    [Fact]
    public void Credits_detected_from_chapter_names()
    {
        var chapters = new List<Chapter> { new(0, "Opening"), new(3000, "Middle"), new(5600, "End Credits") };
        Assert.Equal(5600, SegmentPlanner.CreditsFromChapters(chapters, 6000));
        Assert.Null(SegmentPlanner.CreditsFromChapters([new(100, "Credits")], 6000)); // too early to be end credits
    }

    [Fact]
    public void Ranks_average_ties()
    {
        var r = SegmentPlanner.Ranks([1f, 1f, 3f]);
        Assert.Equal(0.25f, r[0], 3);
        Assert.Equal(0.25f, r[1], 3);
        Assert.Equal(1f, r[2], 3);
    }

    [Fact]
    public void Finalists_are_spread_per_zone_and_do_not_overlap()
    {
        var s = Synthetic(7200);
        var settings = new ClipSettings();
        var windows = SegmentPlanner.CandidateWindows(s, settings, new Exclusions { CreditsStart = 7000 }, perZone: 6);

        Assert.Equal(18, windows.Count);
        var sorted = windows.OrderBy(w => w.Start).ToList();
        for (int i = 1; i < sorted.Count; i++)
        {
            Assert.True(sorted[i].Start >= sorted[i - 1].End - 0.001);
        }
    }

    [Fact]
    public void Sound_of_finalists_can_change_the_pick()
    {
        // Flat pace everywhere: without sound the first candidate wins; with sound the loud one must win.
        var s = Synthetic(7200);
        var settings = new ClipSettings { SegmentCount = 1, SoundWeight = 0.5 };
        var ex = new Exclusions { CreditsStart = 7000 };
        var windows = SegmentPlanner.CandidateWindows(s, settings, ex);
        var loud = windows[^1];
        var sound = windows.ToDictionary(w => w.Start, w => w.Start == loud.Start ? -6f : -30f);

        var plan = SegmentPlanner.Plan(s, settings, ex, sound);

        Assert.Equal(loud.Start, plan.Segments[0].Start, 3);
    }
}
