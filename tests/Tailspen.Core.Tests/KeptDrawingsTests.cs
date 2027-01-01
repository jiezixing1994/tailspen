using System.Text;
using Tailspen.Core;
using Xunit;

namespace Tailspen.Core.Tests;

public sealed class KeptDrawingsTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);
    private readonly string _folder = Path.Combine(Directory.CreateTempSubdirectory("kept").FullName, "kept");
    private readonly List<string> _log = [];
    private readonly List<KeptDrawings> _open = [];

    public void Dispose()
    {
        _open.ForEach(k => k.Dispose());
        Directory.Delete(Path.GetDirectoryName(_folder)!, recursive: true);
    }

    private KeptDrawings Open()
    {
        var kept = new KeptDrawings(_folder, text => { lock (_log) _log.Add(text); });
        _open.Add(kept);
        return kept;
    }

    private static KeptScreen Screen(string picture) => new(new(0, 0, 1920, 1080), to => to.Write(Encoding.UTF8.GetBytes(picture)));

    private static List<Stroke> Marks(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new Stroke(i, new InkStyle(Tool.Pen, 0xFF0000, 6, TimeSpan.FromSeconds(3)), [new(i, 1), new(20, 30.5)], new(20, 30.5), default, null))];

    private string PictureOf(KeptFrozen frozen) => File.ReadAllText(Path.Combine(_folder, frozen.Screens.Single().File!));
    private string Aside(string place) => Directory.GetDirectories(_folder, place + " *").Single();
    private string[] PicturesOnDisk => Directory.GetFiles(_folder, "*.png");

    [Fact]
    public void A_frozen_drawing_and_the_boards_are_there_at_the_next_start()
    {
        KeptDrawings kept = Open();
        List<Stroke> marks = Marks(3);
        kept.KeepFrozen(marks, [Screen("A")], []);
        kept.KeepBoard(BoardColor.Black, Marks(2));
        Assert.True(kept.Flush(Long));

        KeptDrawings next = Open();
        KeptFrozen frozen = next.LoadFrozen()!;
        Assert.Equal("A", PictureOf(frozen));
        Assert.Equal(new Area(0, 0, 1920, 1080), frozen.Screens[0].Monitor);
        Assert.True(frozen.Strokes.Zip(marks).All(p => p.First.IsCopyOf(p.Second)));
        Assert.Equal([-3, -2, -1], frozen.Strokes.Select(s => s.Id));
        Assert.Equal(2, next.LoadBoard(BoardColor.Black).Count);
        Assert.Empty(next.LoadBoard(BoardColor.White));
    }

    [Fact]
    public void Pictures_are_written_once_and_the_ones_still_wanted_stay()
    {
        KeptDrawings kept = Open();
        KeptScreen a = Screen("A"), b = Screen("B");
        kept.KeepFrozen(Marks(1), [a], []);
        kept.Flush(Long);
        string? file = a.File;
        kept.KeepFrozen(Marks(2), [a], []);
        kept.Flush(Long);
        Assert.Equal(file, a.File);

        // Frozen again and drawn on, then undone: the one before is wanted again.
        kept.KeepFrozen(Marks(1), [b], [a, b]);
        kept.Flush(Long);
        Assert.Equal("B", PictureOf(Open().LoadFrozen()!));
        kept.KeepFrozen(Marks(2), [a], [a, b]);
        kept.Flush(Long);
        Assert.Equal("A", PictureOf(Open().LoadFrozen()!));

        kept.KeepFrozen(Marks(1), [b], [b]);
        kept.Flush(Long);
        Assert.Equal("B", PictureOf(Open().LoadFrozen()!));
        Assert.Single(PicturesOnDisk);
    }

    [Fact]
    public void Clearing_forgets_it_and_undo_brings_it_back()
    {
        KeptDrawings kept = Open();
        KeptScreen a = Screen("A");
        kept.KeepFrozen(Marks(1), [a], []);
        kept.Flush(Long);
        kept.KeepFrozen([], [], [a]);
        kept.Flush(Long);
        Assert.Null(Open().LoadFrozen());
        kept.KeepFrozen(Marks(1), [a], [a]);
        kept.Flush(Long);
        Assert.Equal("A", PictureOf(Open().LoadFrozen()!));
        kept.KeepFrozen([], [], []);
        Assert.True(kept.Flush(Long));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Ending_in_the_middle_of_a_save_leaves_the_drawing_before()
    {
        KeptDrawings kept = Open();
        kept.KeepFrozen(Marks(1), [Screen("A")], []);
        kept.Flush(Long);
        // Half a picture, then half a new file: what a crash leaves.
        kept.KeepFrozen(Marks(2), [new KeptScreen(new(0, 0, 10, 10), to => { to.WriteByte(1); throw new IOException("ended"); })], []);
        Assert.False(kept.Flush(TimeSpan.FromMilliseconds(300)));
        File.WriteAllText(Path.Combine(_folder, "frozen.json.new"), "{\"Format\":1,");
        KeptFrozen frozen = Open().LoadFrozen()!;
        Assert.Equal("A", PictureOf(frozen));
        Assert.Single(frozen.Strokes);
    }

    [Fact]
    public void A_save_that_fails_is_tried_until_it_works_and_the_newest_wins()
    {
        KeptDrawings kept = Open();
        int told = 0, tries = 0;
        kept.Trouble += () => Interlocked.Increment(ref told);
        kept.KeepFrozen(Marks(1), [new KeptScreen(new(0, 0, 10, 10), to => { if (Interlocked.Increment(ref tries) < 8) throw new InvalidOperationException("disk full"); to.WriteByte(65); })], []);
        Assert.True(kept.Flush(Long));
        Assert.Equal("A", PictureOf(Open().LoadFrozen()!));
        Assert.Equal(1, told);
        Assert.Single(_log, text => text.Contains("disk full"));
    }

    [Theory]
    [InlineData("{ not a file", "broken")]
    [InlineData("{\"Format\":1,\"Marks\":[{\"Tool\":\"Pen\"}]}", "broken")]
    [InlineData("{\"Format\":1,\"Screens\":[{\"Monitor\":{\"Width\":5,\"Height\":5},\"File\":\"../x.png\"}],\"Marks\":[]}", "broken")]
    [InlineData("{\"Format\":9,\"Marks\":\"new\"}", "newer")]
    public void A_file_that_cannot_be_used_is_set_aside(string text, string place)
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "frozen.json");
        File.WriteAllText(path, text);
        File.WriteAllText(Path.Combine(_folder, "frozen-1.png"), "old");
        KeptDrawings kept = Open();
        Assert.Null(kept.LoadFrozen());
        Assert.Equal(text, File.ReadAllText(Path.Combine(Aside(place), "frozen.json")));
        kept.KeepFrozen(Marks(1), [Screen("A")], []);
        Assert.True(kept.Flush(Long));
        Assert.NotNull(Open().LoadFrozen());
        Assert.Equal("old", File.ReadAllText(Path.Combine(Aside(place), "frozen-1.png")));
    }

    [Fact]
    public void A_picture_that_cannot_be_moved_at_once_is_not_lost()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "frozen.json"), "{ damaged");
        File.WriteAllText(Path.Combine(_folder, "frozen-1.png"), "one");
        File.WriteAllText(Path.Combine(_folder, "frozen-2.png"), "two");
        // The second picture cannot move: something with its name is there already, in every folder of these seconds.
        string[] blocked = [.. Enumerable.Range(0, 4).Select(i => Path.Combine(_folder, $"broken {DateTime.Now.AddSeconds(i):yyyy-MM-dd HHmmss}", "frozen-2.png"))];
        foreach (string path in blocked) Directory.CreateDirectory(path);
        KeptDrawings kept = Open();
        Assert.Null(kept.LoadFrozen());
        kept.KeepFrozen(Marks(1), [Screen("A")], []);
        Assert.False(kept.Flush(TimeSpan.FromMilliseconds(300)));
        foreach (string path in blocked) Directory.Delete(path);
        Assert.True(kept.Flush(Long));
        string aside = Path.GetDirectoryName(Directory.GetFiles(_folder, "frozen.json", SearchOption.AllDirectories).Single(p => Path.GetDirectoryName(p) != _folder))!;
        Assert.Equal("one", File.ReadAllText(Path.Combine(aside, "frozen-1.png")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(aside, "frozen-2.png")));
        Assert.Equal("A", PictureOf(Open().LoadFrozen()!));
    }

    [Fact]
    public void Switched_off_and_on_again_it_is_kept_again()
    {
        KeptDrawings kept = Open();
        KeptScreen a = Screen("A");
        kept.KeepFrozen(Marks(1), [a], []);
        kept.Flush(Long);
        kept.KeepFrozen([], [], []);
        kept.Flush(Long);
        kept.KeepFrozen(Marks(1), [a], []);
        kept.Flush(Long);
        Assert.Equal("A", PictureOf(Open().LoadFrozen()!));
    }

    [Fact]
    public void One_that_cannot_be_saved_holds_up_nothing_and_leaves_nothing_behind()
    {
        KeptDrawings kept = Open();
        kept.KeepFrozen(Marks(1), [new KeptScreen(new(0, 0, 10, 10), to => { to.WriteByte(1); throw new IOException("disk full"); })], []);
        kept.Flush(TimeSpan.FromMilliseconds(300));
        kept.KeepBoard(BoardColor.White, Marks(2));
        Assert.False(kept.Flush(TimeSpan.FromMilliseconds(600)));
        Assert.Equal(2, Open().LoadBoard(BoardColor.White).Count);
        kept.KeepFrozen([], [], []);
        Assert.True(kept.Flush(Long));
        Assert.Empty(PicturesOnDisk);
    }

    [Fact]
    public void Kept_marks_come_back_in_the_session_below_new_ones()
    {
        var s = new InkSession();
        s.Restore([.. Marks(2).Select((m, i) => SavedMark.Write(m).ToStroke(i - 2))], [SavedMark.Write(Marks(1)[0]).ToStroke(-1)], []);
        Assert.True(s.Recall(default));
        Assert.Equal(2, s.FrozenInk.Strokes.Count);
        Assert.False(s.FrozenInk.Undo(default));
        s.Clear(default);
        Assert.Empty(s.FrozenInk.Strokes);
        s.Undo(default);
        Assert.Equal(2, s.FrozenInk.Strokes.Count);
        s.Escape(default);
        Assert.Equal(2, s.LastFrozen!.Strokes.Count);
        Assert.Single(s.InkOn(BoardColor.White).Strokes);

        Action giveBack = s.Lend();
        Assert.Null(s.LastFrozen);
        Assert.Empty(s.InkOn(BoardColor.White).Strokes);
        giveBack();
        Assert.Equal(2, s.LastFrozen!.Strokes.Count);
        Assert.Single(s.InkOn(BoardColor.White).Strokes);
    }
}
