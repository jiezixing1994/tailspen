using Xunit;

namespace Tailspen.Core.Tests;

public sealed class ReplayFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("tailspen").FullName;
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(1873.4);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static List<Stroke> OneOfEach()
    {
        var s = new InkSession();
        var ink = new InkDocument(false, replay: true);
        s.UseReplay(ink, default);
        s.SetDrawing(true, default);
        int i = 0;
        foreach (Tool tool in Enum.GetValues<Tool>().Where(t => t != Tool.Eraser))
        {
            s.SetReplayTime(TimeSpan.FromSeconds(i * 1.5), false);
            s.Style = new InkStyle(tool, 0x123456, 20, i % 2 == 0 ? TimeSpan.FromSeconds(4) : null, tool.CanDash(), tool.CanHaveTip() ? LineTip.Dot : LineTip.None);
            s.PointerDown(new(-100.5, i), default);
            s.PointerMove(new(50, i + 30.25), TimeSpan.FromMilliseconds(8));
            if (tool == Tool.Text) s.FinishTyping("gänk \"here\"", new(90, 40), default);
            else s.PointerUp(default);
            i++;
        }
        return [.. ink.All];
    }

    [Fact]
    public void Every_kind_of_mark_comes_back_the_same()
    {
        List<Stroke> before = OneOfEach();
        var files = new ReplayFiles(Path.Combine(_folder, "new"));
        string path = files.PathFor("abc", Length);
        var window = new Area(0, 0, 1920, 1080);
        ReplayFiles.Save(path, before, Length, window);
        SavedReplay after = ReplayFiles.Load(path);

        Assert.Equal(window, after.Window);
        Assert.Equal(before.Count, after.Strokes.Count);
        foreach ((Stroke a, Stroke b) in before.Zip(after.Strokes))
        {
            Assert.Equal((a.Style, a.From, a.Until, a.Text, a.Number), (b.Style, b.From, b.Until, b.Text, b.Number));
            Assert.Equal(a.Points.Count, b.Points.Count);
            Assert.All(a.Points.Zip(b.Points), p => Assert.True(p.First.DistanceTo(p.Second) < 0.1));
            Assert.True(b.IsFinished && b.Id < 0);
        }
        Assert.Equal(after.Strokes.OrderBy(s => s.Id), after.Strokes);
    }

    [Fact]
    public void A_replay_is_found_again_if_its_length_is_reported_a_little_differently()
    {
        var files = new ReplayFiles(_folder);
        string path = files.PathFor("abc", Length);
        ReplayFiles.Save(path, OneOfEach(), Length, null);
        Assert.Equal(path, files.PathFor("abc", Length + TimeSpan.FromSeconds(1.5)));
        Assert.NotEqual(path, files.PathFor("abc", Length + TimeSpan.FromSeconds(60)));
        Assert.NotEqual(path, files.PathFor("abd", Length));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("null")]
    [InlineData("""{"Format":1,"Marks":[{"Points":[1],"End":[1,2],"Size":5}]}""")]
    [InlineData("""{"Format":1,"Marks":[{"Tool":"Text","Points":[1,2],"End":[1,2],"Size":5}]}""")]
    [InlineData("""{"Format":1,"Marks":[null]}""")]
    public void A_damaged_file_is_set_aside(string text)
    {
        string path = Path.Combine(_folder, "abc-1.json");
        File.WriteAllText(path, text);
        Assert.Empty(ReplayFiles.Load(path).Strokes);
        Assert.Equal(text, File.ReadAllText(Path.ChangeExtension(path, ".broken")));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_file_from_a_newer_version_is_not_touched()
    {
        string path = Path.Combine(_folder, "abc-1.json");
        File.WriteAllText(path, """{"Format":2,"Marks":"something new"}""");
        Assert.ThrowsAny<IOException>(() => ReplayFiles.Load(path));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void A_replay_without_drawings_makes_no_file_but_deleting_them_all_is_kept()
    {
        string path = Path.Combine(_folder, "abc-1.json");
        ReplayFiles.Save(path, [], Length, null);
        Assert.False(File.Exists(path));
        ReplayFiles.Save(path, OneOfEach(), Length, null);
        ReplayFiles.Save(path, [], Length, null);
        Assert.Empty(ReplayFiles.Load(path).Strokes);
    }

    [Theory]
    [InlineData("", "[General]\nEnableReplayApi=1\n")]
    [InlineData("[General]\r\nWidth=1920\r\n\r\n[HUD]\r\nA=1\r\n", "[General]\r\nEnableReplayApi=1\r\nWidth=1920\r\n\r\n[HUD]\r\nA=1\r\n")]
    [InlineData("[HUD]\r\nEnableReplayApi=0\r\n[General]\r\nenablereplayapi = 0\r\nX=2", "[HUD]\r\nEnableReplayApi=0\r\n[General]\r\nEnableReplayApi=1\r\nX=2")]
    [InlineData("[HUD]\nA=1", "[HUD]\nA=1\n[General]\nEnableReplayApi=1\n")]
    [InlineData("[General]", "[General]\nEnableReplayApi=1\n")]
    [InlineData("[General]\nEnableReplayApi=1\n", "[General]\nEnableReplayApi=1\n")]
    public void League_settings_get_only_the_one_line(string before, string after)
    {
        Assert.Equal(after, LeagueConfig.Enable(before));
        Assert.True(LeagueConfig.IsOn(after));
    }

    [Fact]
    public void The_league_file_keeps_every_other_byte_and_a_copy()
    {
        string path = Path.Combine(_folder, "game.cfg");
        byte[] odd = [.. "[General]\r\nName="u8, 0xE9, 0xFF, 0x80, .. "\r\n"u8];
        File.WriteAllBytes(path, odd);
        Assert.True(LeagueConfig.EnableIn(path));
        Assert.Equal(odd, File.ReadAllBytes(path + ".tailspen-backup"));
        byte[] now = File.ReadAllBytes(path);
        Assert.Equal(odd.Length + "EnableReplayApi=1\r\n".Length, now.Length);
        Assert.Equal(odd[^6..], now[^6..]);
        Assert.False(LeagueConfig.EnableIn(path));
    }

    [Fact]
    public void The_league_folder_is_read_from_riots_record()
    {
        Assert.Equal("D:/Games/League of Legends", LeagueConfig.FolderFrom("a: 1\r\nproduct_install_full_path: \"D:/Games/League of Legends\"\r\nproduct_install_root: \"D:/Games\"\r\n"));
        Assert.Null(LeagueConfig.FolderFrom("nothing here"));
    }
}
