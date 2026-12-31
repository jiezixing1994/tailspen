using Tailspen.Core;
using Xunit;

namespace Tailspen.Core.Tests;

/// <summary>The lesson recap is taken when a frozen screen is left, so every mark must have been reported by then.</summary>
public class LeavingTests
{
    private static readonly TimeSpan Now = TimeSpan.FromSeconds(1);

    private static (InkSession Session, List<(Surface Surface, int Marks)> Seen) Frozen(Tool tool)
    {
        var session = new InkSession { Style = new ToolBox(new Settings()).Style with { Tool = tool } };
        session.Freeze(Now);
        var seen = new List<(Surface, int)>();
        session.Changed += () => seen.Add((session.Surface, session.FrozenInk.Strokes.Count));
        return (session, seen);
    }

    [Fact]
    public void Text_finished_while_leaving_is_reported_on_the_frozen_screen()
    {
        var (session, seen) = Frozen(Tool.Text);
        session.PointerDown(new(10, 10), Now);
        session.Escape(Now);
        session.FinishTyping("gank", new(60, 40), Now);
        Assert.Contains((Surface.Frozen, 1), seen);
        Assert.Equal(Surface.Live, session.Surface);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_mark_cut_short_is_reported_on_the_frozen_screen(bool locked)
    {
        var (session, seen) = Frozen(Tool.Pen);
        session.PointerDown(new(10, 10), Now);
        session.PointerMove(new(50, 50), Now);
        if (locked) session.EnvironmentChanged(Now);
        else
        {
            session.Escape(Now);
            session.PointerUp(Now);
        }
        Assert.Contains((Surface.Frozen, 1), seen);
        Assert.Equal(Surface.Live, session.Surface);
    }

    [Fact]
    public void A_mark_overlaps_only_the_monitor_it_is_on()
    {
        var (session, _) = Frozen(Tool.Pen);
        session.PointerDown(new(10, 10), Now);
        session.PointerMove(new(50, 50), Now);
        session.PointerUp(Now);
        Stroke mark = session.FrozenInk.Strokes[0];
        Assert.True(mark.Overlaps(0, 0, 1920, 1080));
        Assert.False(mark.Overlaps(1920, 0, 1920, 1080));
    }

    [Fact]
    public void A_locked_settings_file_is_never_overwritten()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        new SettingsFile(path).Save(new Settings { FadeSeconds = 17 });
        var file = new SettingsFile(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            file.Load(out string? problem);
            Assert.NotNull(problem);
        }
        file.Save(new Settings());
        Assert.True(file.IsLocked);
        Assert.Equal(17, new SettingsFile(path).Load(out _).FadeSeconds);
    }
}
