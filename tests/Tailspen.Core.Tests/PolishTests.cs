using Tailspen.Core;
using Xunit;

namespace Tailspen.Core.Tests;

/// <summary>Bringing back the last frozen screen, erasing with the right button, and changing keys.</summary>
public class PolishTests
{
    private static readonly InkStyle Stays = new(Tool.Pen, 0xFF0000, 6, null);
    private static readonly InkStyle Fades = new(Tool.Pen, 0xFF0000, 6, TimeSpan.FromSeconds(3));
    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    private static InkSession Session(InkStyle? style = null) => new() { Style = style ?? Stays };

    private static void Draw(InkSession s, double y, double now)
    {
        s.PointerDown(new(0, y), At(now));
        s.PointerMove(new(100, y), At(now));
        s.PointerUp(At(now));
    }

    private static InkSession WithLastFrozen()
    {
        InkSession s = Session();
        s.Freeze(At(0));
        Draw(s, 50, 1);
        s.Escape(At(2));
        return s;
    }

    [Fact]
    public void A_frozen_drawing_comes_back_with_its_undo_steps()
    {
        InkSession s = WithLastFrozen();
        Assert.Empty(s.LiveInk.Strokes);

        Assert.True(s.Recall(At(3)));
        Assert.Equal(Surface.Frozen, s.Surface);
        Assert.Single(s.Document.Strokes);
        Assert.True(s.Undo(At(4)));
        Assert.Empty(s.Document.Strokes);
        s.Redo(At(4));
        s.Escape(At(5));
        Assert.True(s.Recall(At(6)));
        Assert.Single(s.Document.Strokes);
    }

    [Fact]
    public void Locking_the_computer_keeps_the_frozen_drawing()
    {
        InkSession s = Session();
        s.Freeze(At(0));
        Draw(s, 50, 1);
        s.ToggleBoard(BoardColor.White, At(2)); // also with a board on top
        s.EnvironmentChanged(At(3));
        Assert.Single(s.LastFrozen!.Strokes);
    }

    [Fact]
    public void An_empty_frozen_screen_does_not_replace_the_last_drawing()
    {
        InkSession s = WithLastFrozen();
        s.Freeze(At(3));
        s.Escape(At(4));
        Assert.Single(s.LastFrozen!.Strokes);
    }

    [Fact]
    public void A_drawing_that_was_brought_back_and_cleared_is_forgotten()
    {
        InkSession s = WithLastFrozen();
        s.Recall(At(3));
        s.Clear(At(4));
        s.Escape(At(5));
        Assert.Null(s.LastFrozen);
        Assert.False(s.Recall(At(6)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Live_ink_waits_beneath_a_drawing_that_came_back(bool boardOnTop)
    {
        InkSession s = WithLastFrozen();
        s.Style = Fades;
        s.SetDrawing(true, At(3));
        Draw(s, 200, 3);
        s.Recall(At(4));
        s.Tick(At(60));
        Assert.Single(s.LiveInk.Strokes);
        Assert.Equal(50, s.Document.Strokes.Single().Points[0].Y);
        if (boardOnTop)
        {
            s.ToggleBoard(BoardColor.Black, At(60));
            s.Escape(At(60));
            Assert.Equal(Surface.Frozen, s.Surface);
            s.Tick(At(70));
            Assert.Single(s.LiveInk.Strokes);
        }
        s.Escape(At(70));
        s.Tick(At(72));
        Assert.Single(s.LiveInk.Strokes); // its time starts again when it is seen again
        s.Tick(At(74));
        Assert.Empty(s.LiveInk.Strokes);
    }

    [Fact]
    public void It_only_comes_back_over_the_live_screen()
    {
        InkSession s = WithLastFrozen();
        s.Freeze(At(3));
        Assert.False(s.Recall(At(3)));
        Draw(s, 80, 4);
        Assert.Equal(80, s.Document.Strokes.Single().Points[0].Y);
        s.Escape(At(5));
        s.ToggleBoard(BoardColor.White, At(6));
        Assert.False(s.Recall(At(6)));
    }

    [Fact]
    public void Over_a_replay_it_keeps_its_own_ink()
    {
        InkSession s = WithLastFrozen();
        var replay = new InkDocument(fades: true, replay: true);
        s.UseReplay(replay, At(3));
        s.SetReplayTime(At(100), running: true);
        s.SetDrawing(true, At(3));
        Draw(s, 300, 3);

        Assert.True(s.Recall(At(4)));
        Assert.Equal(50, s.Document.Strokes.Single().Points[0].Y);
        Draw(s, 60, 5);
        s.Escape(At(6));
        Assert.Single(replay.All);
        Assert.Equal(2, s.LastFrozen!.Strokes.Count);
    }

    [Fact]
    public void A_frozen_replay_is_not_the_last_drawing()
    {
        InkSession s = WithLastFrozen();
        InkDocument before = s.LastFrozen!;
        s.UseReplay(new InkDocument(fades: true, replay: true), At(3));
        s.Freeze(At(3));
        Draw(s, 300, 4);
        s.Escape(At(5));
        Assert.Same(before, s.LastFrozen);
    }

    [Fact]
    public void The_right_button_erases_with_its_own_size_and_is_one_step()
    {
        InkSession s = Session();
        s.Freeze(At(0));
        Draw(s, 50, 1);
        Draw(s, 100, 1);
        s.PointerDown(new(50, 10), At(2), eraser: 40); // out of reach
        Assert.Equal(2, s.Document.Strokes.Count);
        s.PointerMove(new(50, 32), At(2)); // 18 away: only a wide eraser reaches it
        Assert.Single(s.Document.Strokes);
        s.PointerMove(new(50, 100), At(2));
        s.PointerUp(At(2));
        Assert.Empty(s.Document.Strokes);
        Assert.True(s.Undo(At(3)));
        Assert.Equal(2, s.Document.Strokes.Count);
    }

    // --- Keys

    private static readonly KeyChoice Q = new(0x10), FreezeKey = new(0x29, Ctrl: true);

    [Fact]
    public void Two_commands_trade_keys()
    {
        var s = new Settings();
        Assert.Equal(new(true, Command.Highlighter), s.ChangeKey(Command.Pen, new(0x11)));
        Assert.Equal(new KeyChoice(0x11), s.Keys[Command.Pen]);
        Assert.Equal(Q, s.Keys[Command.Highlighter]);
    }

    [Fact]
    public void Keys_that_work_everywhere_never_take_a_letter()
    {
        var s = new Settings();
        Assert.False(s.ChangeKey(Command.Freeze, Q).Changed);
        Assert.False(s.ChangeKey(Command.Record, Q with { Shift = true }).Changed);
        Assert.False(s.ChangeKey(Command.NextDrawing, Q).Changed);
        Assert.False(s.ChangeKey(Command.Draw, Q).Changed);
        Assert.Equal(new(false, Command.Freeze), s.ChangeKey(Command.Pen, FreezeKey)); // Freeze would get Q
        Assert.Equal(Settings.DefaultKeys, s.Keys);

        Assert.True(s.ChangeKey(Command.Freeze, new(0x42)).Changed);  // F8
        Assert.True(s.ChangeKey(Command.Draw, new(0x3A)).Changed);    // Caps Lock
        Assert.True(s.ChangeKey(Command.Draw, new(0x29)).Changed);    // and back
    }

    [Theory]
    [InlineData(0x1Eu)] [InlineData(0x39u)] [InlineData(0x0Eu)] [InlineData(0x47u)] [InlineData(0x52u)] [InlineData(0xE04Du)] [InlineData(0xE047u)] [InlineData(0xE053u)]
    public void Draw_never_takes_a_key_that_writes_or_moves_through_text(uint key)
    {
        var s = new Settings();
        Assert.False(s.ChangeKey(Command.Draw, new(key)).Changed);
        Assert.False(s.ChangeKey(Command.Draw, new(key, Shift: true)).Changed);
        Assert.True(s.ChangeKey(Command.Draw, new(key, Ctrl: true)).Changed);
    }

    [Fact]
    public void Every_starting_key_is_allowed_and_used_once()
    {
        Assert.All(Settings.DefaultKeys, k => Assert.True(Settings.CanHave(k.Key, k.Value)));
        Assert.Equal(Enum.GetValues<Command>().Length, Settings.DefaultKeys.Values.Distinct().Count());
    }
}
