using Xunit;

namespace Tailspen.Core.Tests;

/// <summary>Drawings must survive whatever League and the disk do.</summary>
public sealed class ReplayDrawingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("tailspen").FullName;
    private static TimeSpan Sec(double s) => TimeSpan.FromSeconds(s);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ReplayDrawings Open(double length = 1800) => new(new ReplayFiles(_folder), default) { Length = Sec(length) };

    private static void Draw(ReplayDrawings d, double at)
    {
        var s = new InkSession();
        s.UseReplay(d.Ink, default);
        s.SetReplayTime(Sec(at), false);
        s.SetDrawing(true, default);
        s.PointerDown(new(1, 2), default);
        s.PointerUp(default);
    }

    private double[] Saved(string? who = "abc", double length = 1800)
    {
        ReplayDrawings d = Open(length);
        Assert.True(d.Update(who, ReplayDrawings.WaitForPlayers));
        return [.. d.Ink.All.Select(s => s.From.TotalSeconds)];
    }

    [Fact]
    public void Saves_a_second_after_a_change_and_not_without_one()
    {
        ReplayDrawings d = Open();
        Assert.True(d.Update("abc", Sec(0)));
        Assert.False(d.Update("abc", Sec(5)));
        Assert.Empty(Directory.GetFiles(_folder));
        Draw(d, 10);
        d.Update("abc", Sec(6));
        Assert.True(d.HasUnsaved);
        d.Update("abc", Sec(7));
        Assert.False(d.HasUnsaved);
        Assert.Equal([10], Saved());
    }

    [Fact]
    public void Marks_drawn_before_the_replay_is_recognized_join_the_saved_ones()
    {
        ReplayDrawings d = Open();
        Draw(d, 10);
        Assert.True(d.Finish("abc", Sec(1)));
        d = Open();
        Draw(d, 20);
        d.Update(null, Sec(1));
        d.Update(null, Sec(3));
        Assert.Equal([10], Saved()); // not replaced while unknown
        d.Update("abc", Sec(4));
        Assert.True(d.Finish("abc", Sec(5)));
        Assert.Equal([10, 20], Saved().Order());
    }

    [Fact]
    public void Without_the_players_the_exact_length_is_enough()
    {
        ReplayDrawings d = Open(1873.44);
        Draw(d, 10);
        Assert.True(d.Finish(null, Sec(2)));
        Assert.Equal([10], Saved(null, 1873.44));
        Assert.Empty(Saved(null, 1874));
        Assert.Equal([10], Saved("abc", 1873.44)); // League tells us next time
        Assert.Empty(Saved("abc", 1874.4));
    }

    [Fact]
    public void Drawings_join_the_replays_own_file_when_League_says_late_who_played()
    {
        ReplayDrawings d = Open();
        Draw(d, 10);
        Assert.True(d.Finish("abc", Sec(1)));
        d = Open(1801); // near enough with the players, too far without
        Assert.True(d.Update(null, ReplayDrawings.WaitForPlayers));
        Draw(d, 20);
        d.Update(null, Sec(11));
        d.Update(null, Sec(12));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);

        d.Update("abc", Sec(13));
        d.Update("abc", Sec(14));
        Assert.False(d.HasUnsaved);
        string old = Assert.Single(Directory.GetFiles(_folder, "*.moved"));
        Assert.Single(Directory.GetFiles(_folder, "*.json"));
        Assert.Equal([10, 20], Saved().Order());
        Assert.Equal(2, d.Ink.All.Select(s => s.Id).Distinct().Count());

        File.Move(old, Path.ChangeExtension(old, ".json")); // as if the program ended halfway
        d = Open(1801);
        Assert.True(d.Update(null, ReplayDrawings.WaitForPlayers));
        d.Update("abc", Sec(11));
        Assert.True(d.Finish("abc", Sec(12)));
        Assert.Equal([10, 20], Saved().Order());
    }

    [Fact]
    public void Drawings_stay_where_they_are_if_the_replays_own_file_is_newer()
    {
        ReplayDrawings d = Open(1801);
        Assert.True(d.Update(null, ReplayDrawings.WaitForPlayers));
        string newer = Path.Combine(_folder, "abc-1800.0.json");
        File.WriteAllText(newer, """{"Format":99}""");
        d.Update("abc", Sec(11));
        Assert.False(d.CannotBeSaved);
        Draw(d, 20);
        Assert.True(d.Finish("abc", Sec(12)));
        Assert.Equal([20], Saved(null, 1801));
        Assert.Equal("""{"Format":99}""", File.ReadAllText(newer));
    }

    [Fact]
    public void A_file_found_by_length_alone_is_kept_when_League_says_late_who_played()
    {
        ReplayDrawings d = Open();
        Assert.True(d.Update(null, ReplayDrawings.WaitForPlayers));
        Draw(d, 20);
        d.Update("abc", Sec(11));
        Assert.True(d.Finish("abc", Sec(12)));
        Assert.Single(Directory.GetFiles(_folder));
        Assert.Equal([20], Saved());
    }

    [Fact]
    public void A_busy_file_is_tried_again()
    {
        ReplayDrawings d = Open();
        Draw(d, 10);
        d.Finish("abc", default);
        string path = Assert.Single(Directory.GetFiles(_folder));
        d = Open();
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(d.Update("abc", Sec(1)));
            Assert.False(d.IsLoaded);
            Assert.NotEmpty(d.Trouble);
            Draw(d, 20);
            Assert.False(d.Finish("abc", Sec(2)));
        }
        Assert.True(d.Finish("abc", Sec(3)));
        Assert.Empty(d.Trouble);
        Assert.Equal([10, 20], Saved().Order());
    }

    [Fact]
    public void Gives_up_in_the_end_if_nothing_can_be_saved()
    {
        string blocked = Path.Combine(_folder, "file");
        File.WriteAllText(blocked, "");
        var d = new ReplayDrawings(new ReplayFiles(blocked), default) { Length = Sec(1800) };
        Draw(d, 10);
        Assert.False(d.Finish("abc", Sec(1)));
        Assert.True(d.Finish("abc", Sec(7)));
        Assert.True(d.HasUnsaved);
    }

    [Fact]
    public void A_newer_file_is_never_replaced()
    {
        string path = Path.Combine(_folder, "abc-1800.0.json");
        File.WriteAllText(path, """{"Format":99}""");
        ReplayDrawings d = Open();
        Assert.False(d.Update("abc", Sec(1)));
        Assert.True(d.CannotBeSaved);
        Draw(d, 10);
        d.Update("abc", Sec(20));
        Assert.True(d.Finish("abc", Sec(21)));
        Assert.Equal("""{"Format":99}""", File.ReadAllText(path));
    }
}
