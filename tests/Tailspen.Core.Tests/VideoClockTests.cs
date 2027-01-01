using System.Diagnostics;
using Xunit;

namespace Tailspen.Core.Tests;

public class VideoClockTests
{
    private readonly VideoClock _clock = new();
    private double _now;

    private static TimeSpan Sec(double s) => TimeSpan.FromSeconds(s);

    private static SharedMedia Video(string name = "Lesson", double at = 10, double length = 600, string artist = "Coach", bool playing = true, double speed = 1, bool canSeek = true, string app = "chrome") =>
        new(app, name, artist, Sec(at), Sec(length), speed, playing, canSeek);

    /// <param name="title">The tab in front.</param>
    private ReplayState See(double after, SharedMedia? media, string? title = null, params SharedMedia[] more)
    {
        _now += after;
        List<SharedMedia> all = [.. more];
        if (media is not null) all.Add(media);
        return _clock.Update(all, [new("chrome", (title ?? media?.Name ?? "New Tab") + " - YouTube - Google Chrome")], (long)(_now * Stopwatch.Frequency));
    }

    private ReplayState Settle(SharedMedia media)
    {
        See(0, media);
        return See(0.5, media);
    }

    [Theory]
    [InlineData("my lesson.mp4 - Google Chrome", "my lesson.mp4", true)]
    [InlineData("(3) Baron fight - YouTube - Google Chrome", "Baron fight", true)]
    [InlineData("(99+) Baron fight - YouTube - Google Chrome", "Baron fight", true)]
    [InlineData("Baron  fight and 16 more pages - Personal - Microsoft\u200b Edge", "Baron fight", true)]
    [InlineData("(Live) Baron fight - YouTube", "(Live) Baron fight", true)]
    [InlineData("Baron", "Baron", true)]
    [InlineData("11.mp4 - Google Chrome", "1.mp4", false)]
    [InlineData("1.mp40 - Google Chrome", "1.mp4", false)]
    [InlineData("How to take Baron fight - YouTube", "Baron fight", false)]
    [InlineData("New Tab - Google Chrome", "", false)]
    public void The_window_is_found_by_the_name_of_its_tab(string title, string name, bool same) => Assert.Equal(same, VideoClock.IsTitleOf(title, name));

    [Fact]
    public void A_video_connects_once_its_name_and_length_have_settled()
    {
        Assert.False(See(0, Video()).IsConnected);
        Assert.False(See(0.3, Video(at: 10.3)).IsConnected);
        ReplayState s = See(0.3, Video(at: 10.6));
        Assert.True(s.IsConnected);
        Assert.Equal(Sec(10.6), s.Playback.Time);
        Assert.True(s.Playback.IsRunning);
        Assert.NotNull(s.Fingerprint);
    }

    [Fact]
    public void The_next_video_lets_go_at_once_and_half_changed_ones_never_count()
    {
        ReplayState first = Settle(Video());
        Assert.False(See(0.1, Video(length: 300)).IsConnected);        // the length comes first
        Assert.False(See(0.1, Video("Next", length: 300)).IsConnected);
        Assert.False(See(0.4, Video("Next", length: 300)).IsConnected);
        ReplayState next = See(0.1, Video("Next", length: 300));
        Assert.True(next.IsConnected);
        Assert.NotEqual(first.Connection, next.Connection);
        Assert.NotEqual(first.Fingerprint, next.Fingerprint);
    }

    [Fact]
    public void Small_corrections_of_the_length_are_the_same_video()
    {
        int connection = Settle(Video()).Connection;
        Assert.Equal(connection, See(0.1, Video(length: 600.4)).Connection);
    }

    [Fact]
    public void Waiting_for_data_or_pausing_stops_the_clock()
    {
        Settle(Video());
        Assert.False(See(0.1, Video(speed: 0)).Playback.IsRunning);
        Assert.False(See(0.1, Video(playing: false)).Playback.IsRunning);
        Assert.Equal(1.5, See(0.1, Video(speed: 1.5)).Playback.Speed);
        Assert.Equal(Sec(600), See(0.1, Video(at: 700)).Playback.Time);
    }

    [Fact]
    public void Music_nobody_looks_at_is_left_alone()
    {
        Assert.False(See(0, Video("Song"), "Slides").IsConnected);
        Assert.False(See(5, Video("Song"), "Slides").IsConnected);
    }

    [Fact]
    public void Another_tab_in_front_keeps_the_video_open()
    {
        int connection = Settle(Video()).Connection;
        Assert.Equal(connection, See(3, Video(at: 13), "Slides").Connection);
        Assert.Equal(connection, See(3, Video(at: 16)).Connection);
    }

    [Fact]
    public void Music_that_takes_over_the_browser_ends_the_connection()
    {
        Settle(Video());
        Assert.False(See(0.6, Video("Song"), "Lesson").IsConnected);
    }

    [Fact]
    public void A_video_that_has_ended_keeps_its_drawings_until_its_tab_goes()
    {
        int connection = Settle(Video(at: 598)).Connection;
        ReplayState ended = See(1, null, "Lesson");
        Assert.Equal(connection, ended.Connection);
        Assert.True(ended.Ended);
        Assert.Equal(Sec(600), ended.Playback.Time);
        Assert.True(See(60, null, "Lesson").Ended);
        Assert.Equal(connection, See(1, Video(at: 0)).Connection); // played again
        Assert.False(See(1, null, "Slides").IsConnected);
    }

    [Fact]
    public void A_short_gap_does_not_disconnect_but_a_long_one_does()
    {
        int connection = Settle(Video()).Connection;
        Assert.Equal(connection, See(0.2, null, "Lesson").Connection);
        Assert.False(See(0.5, null, "Lesson").IsConnected);
    }

    [Fact]
    public void Live_streams_are_left_alone()
    {
        Assert.False(Settle(Video(canSeek: false)).IsConnected);
        Assert.False(Settle(Video("Live", length: 0)).IsConnected);
        Settle(Video("Stream", at: 3590, length: 3600));
        Assert.False(See(20, Video("Stream", at: 3610, length: 3620)).IsConnected);
        Assert.False(See(5, Video("Stream", at: 3615, length: 3620)).IsConnected);
        Assert.True(Settle(Video()).IsConnected);
    }

    [Fact]
    public void Two_files_with_one_name_are_two_videos()
    {
        int first = Settle(Video("1.mp4", at: 599, artist: "")).Connection;
        Assert.False(See(0.1, Video("1.mp4", at: 0, length: 601.5, artist: "")).IsConnected);
        Assert.NotEqual(first, See(0.6, Video("1.mp4", at: 0, length: 601.5, artist: "")).Connection);
    }

    [Theory]
    [InlineData(301)]  // in the middle of the video
    [InlineData(500)]  // before a video that goes on where the user left it
    public void A_long_advertisement_is_not_taken_for_a_stream(double back)
    {
        Settle(Video(at: 0, length: 90));
        See(89, Video(at: 89, length: 90));
        See(1, Video(at: back, length: 1200));
        Assert.True(See(0.6, Video(at: back, length: 1200)).IsConnected);
    }

    [Fact]
    public void A_stream_that_stops_growing_can_be_followed()
    {
        Settle(Video("Stream", at: 3590, length: 3600));
        Assert.False(See(20, Video("Stream", at: 3610, length: 3620)).IsConnected);
        Assert.False(See(30, Video("Stream", at: 3615, length: 3620)).IsConnected);
        Assert.False(See(31, Video("Stream", at: 3615, length: 3620)).IsConnected); // at its end it may grow yet
        Assert.True(See(1, Video("Stream", at: 100, length: 3620)).IsConnected);
    }

    [Fact]
    public void A_stream_that_grows_in_small_steps_is_noticed()
    {
        Settle(Video("Stream", at: 3590, length: 3600));
        for (int i = 1; i <= 5; i++) See(1, Video("Stream", at: 3590 + i, length: 3600 + i));
        Assert.False(See(0.1, Video("Stream", at: 3595, length: 3605)).IsConnected);
    }

    [Fact]
    public void An_advertisement_before_the_video_is_not_taken_for_a_stream()
    {
        Settle(Video(at: 14, length: 15));
        Assert.True(Settle(Video(at: 0)).IsConnected);
    }

    [Fact]
    public void Files_need_the_exact_length_because_names_repeat()
    {
        Assert.Equal(Sec(0.1), Settle(Video("1.mp4", artist: "")).LengthSlack);
        Assert.Equal(ReplayFiles.LengthSlack, Settle(Video()).LengthSlack);
    }

    [Fact]
    public void The_window_in_front_decides_between_two_browsers()
    {
        SharedMedia chrome = Video(), edge = Video("Other", app: "msedge");
        for (int i = 0; i < 2; i++) _clock.Update([chrome, edge], [new("msedge", "Other - Edge"), new("chrome", "Lesson - Chrome")], i * Stopwatch.Frequency);
        Assert.Equal("Other", _clock.Video!.Name);
    }
}
