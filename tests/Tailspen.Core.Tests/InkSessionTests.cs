using Tailspen.Core;
using Xunit;

namespace Tailspen.Core.Tests;

public class InkSessionTests
{
    private readonly InkSession _s = new();
    private TimeSpan _now = TimeSpan.FromSeconds(100);

    private void Wait(double ms) => _now += TimeSpan.FromMilliseconds(ms);
    private void Down() => _s.DrawKeyDown(_now);
    private void Up() => _s.DrawKeyUp(_now);
    private void Tap() { Down(); Wait(100); Up(); }

    private Stroke Draw()
    {
        _s.BeginStroke(new(0, 0), _now);
        Stroke s = _s.ActiveStroke!;
        _s.ExtendStroke(new(50, 50), _now);
        _s.EndStroke(_now);
        return s;
    }

    private void Expect(Surface surface, InputMode mode)
    {
        Assert.Equal(surface, _s.Surface);
        Assert.Equal(mode, _s.Mode);
    }

    // --- Transition table, "live, pointer" column

    [Fact] public void Press_draws_at_once() { Down(); Expect(Surface.Live, InputMode.Held); Assert.True(_s.IsDrawing); }
    [Fact] public void Tap_keeps_drawing_on() { Tap(); Expect(Surface.Live, InputMode.Latched); }
    [Fact] public void Hold_ends_in_pointer() { Down(); Wait(250); Up(); Expect(Surface.Live, InputMode.Pointer); }
    [Fact] public void Freeze_from_pointer() { _s.Freeze(_now); Expect(Surface.Frozen, InputMode.Pointer); Assert.True(_s.IsDrawing); }
    [Fact] public void Environment_change_in_pointer_is_harmless() { _s.EnvironmentChanged(_now); Expect(Surface.Live, InputMode.Pointer); }

    // --- "live, drawing" column

    [Fact] public void Second_tap_stops_drawing() { Tap(); Wait(1000); Tap(); Expect(Surface.Live, InputMode.Pointer); }
    [Fact] public void Press_while_latched_keeps_drawing() { Tap(); Down(); Assert.True(_s.IsDrawing); }
    [Fact] public void Hold_while_latched_ends_in_pointer() { Tap(); Down(); Wait(400); Up(); Expect(Surface.Live, InputMode.Pointer); }
    [Fact] public void Escape_stops_drawing() { Tap(); _s.Escape(_now); Expect(Surface.Live, InputMode.Pointer); }
    [Fact] public void Freeze_while_latched_returns_to_pointer_not_drawing()
    {
        Tap(); _s.Freeze(_now); _s.Unfreeze(_now);
        Expect(Surface.Live, InputMode.Pointer);
    }
    [Fact] public void Environment_change_stops_drawing() { Tap(); _s.EnvironmentChanged(_now); Expect(Surface.Live, InputMode.Pointer); }

    // --- "frozen" column

    [Fact] public void Draw_key_does_nothing_while_frozen()
    {
        _s.Freeze(_now); Tap();
        Down(); Wait(900); Up();
        Expect(Surface.Frozen, InputMode.Pointer);
        Assert.True(_s.IsDrawing);
    }
    [Fact] public void Escape_leaves_frozen_screen() { _s.Freeze(_now); _s.Escape(_now); Expect(Surface.Live, InputMode.Pointer); }
    [Fact] public void Environment_change_leaves_frozen_screen() { _s.Freeze(_now); _s.EnvironmentChanged(_now); Expect(Surface.Live, InputMode.Pointer); }
    [Fact] public void Clear_on_frozen_screen_stays_frozen()
    {
        _s.Freeze(_now); Draw(); _s.Clear(_now);
        Assert.Empty(_s.Document.Strokes);
        Expect(Surface.Frozen, InputMode.Pointer);
    }

    // --- Awkward sequences

    [Fact] public void A_quick_stroke_is_a_hold_not_a_tap()
    {
        Down(); Wait(20); Draw(); Wait(20); Up();
        Expect(Surface.Live, InputMode.Pointer);
    }

    [Fact] public void Releasing_the_key_mid_stroke_finishes_the_stroke_first()
    {
        Down();
        _s.BeginStroke(new(0, 0), _now); Wait(500); Up();
        Assert.True(_s.IsDrawing);
        _s.EndStroke(_now);
        Expect(Surface.Live, InputMode.Pointer);
        Assert.Single(_s.Document.Strokes);
    }

    [Fact] public void Pressing_again_mid_stroke_keeps_drawing()
    {
        Down(); _s.BeginStroke(new(0, 0), _now); Wait(500); Up();
        Down(); _s.EndStroke(_now);
        Assert.True(_s.IsDrawing);
        Wait(10); Up();
        Expect(Surface.Live, InputMode.Pointer);
    }

    [Fact] public void Escape_mid_stroke_finishes_the_stroke_first()
    {
        Tap(); _s.BeginStroke(new(0, 0), _now); _s.Escape(_now);
        Assert.True(_s.IsDrawing);
        _s.EndStroke(_now);
        Expect(Surface.Live, InputMode.Pointer);
    }

    [Fact] public void Key_released_after_freezing_is_ignored()
    {
        Down(); _s.Freeze(_now); Wait(50); Up();
        Expect(Surface.Frozen, InputMode.Pointer);
    }

    [Fact] public void Key_released_after_freezing_and_unfreezing_is_ignored()
    {
        Down(); _s.Freeze(_now); _s.Unfreeze(_now); Wait(50); Up();
        Expect(Surface.Live, InputMode.Pointer);
    }

    [Fact] public void Escape_while_key_is_down_is_final() { Down(); _s.Escape(_now); Wait(50); Up(); Expect(Surface.Live, InputMode.Pointer); }

    [Fact] public void Freezing_mid_stroke_keeps_the_stroke()
    {
        Down(); _s.BeginStroke(new(0, 0), _now); _s.Freeze(_now);
        Assert.Null(_s.ActiveStroke);
        Assert.Single(_s.Document.Strokes);
    }

    [Fact] public void Nothing_is_drawn_in_pointer_mode()
    {
        _s.BeginStroke(new(0, 0), _now);
        Assert.Null(_s.ActiveStroke);
    }

    // --- Fading

    [Fact] public void Marks_fade_on_the_live_screen()
    {
        Tap(); Stroke s = Draw();
        Wait(2400); Assert.Equal(1, s.Opacity(_now));
        Wait(350); Assert.Equal(0.5, s.Opacity(_now), 3);
        Wait(250); _s.Tick(_now);
        Assert.Empty(_s.Document.Strokes);
    }

    [Fact] public void Marks_stay_on_a_frozen_screen_even_if_drawn_live()
    {
        Tap(); Draw(); Wait(1000);
        _s.Freeze(_now); Draw(); Wait(60_000); _s.Tick(_now);
        Assert.Equal(2, _s.Document.Strokes.Count);
        Assert.All(_s.Document.Strokes, s => Assert.Equal(1, s.Opacity(_now)));
        Assert.False(_s.Document.HasFadingStrokes);
    }

    [Fact] public void A_mark_does_not_fade_while_being_drawn()
    {
        Tap(); _s.BeginStroke(new(0, 0), _now); Wait(10_000); _s.Tick(_now);
        Assert.Equal(1, _s.ActiveStroke!.Opacity(_now));
    }

    [Fact] public void Changing_the_fade_time_affects_new_marks_only()
    {
        Tap(); Draw();
        _s.Style = _s.Style with { FadeAfter = TimeSpan.FromSeconds(10) };
        Draw(); Wait(3000); _s.Tick(_now);
        Assert.Single(_s.Document.Strokes);
    }

    [Fact] public void Fading_can_be_off()
    {
        Tap(); _s.Style = _s.Style with { FadeAfter = null };
        Draw(); Wait(600_000); _s.Tick(_now);
        Assert.Single(_s.Document.Strokes);
        Assert.False(_s.Document.HasFadingStrokes);
    }

    [Fact] public void Frozen_marks_are_gone_after_returning_to_live()
    {
        _s.Freeze(_now); Draw(); _s.Unfreeze(_now);
        Assert.Empty(_s.Document.Strokes);
        _s.Freeze(_now);
        Assert.Empty(_s.Document.Strokes);
    }

    // --- Undo

    [Fact] public void Undo_and_redo_a_mark()
    {
        Tap(); Draw(); _s.Undo(_now);
        Assert.Empty(_s.Document.Strokes);
        _s.Redo(_now);
        Assert.Single(_s.Document.Strokes);
    }

    [Fact] public void An_accidental_clear_can_be_undone_after_the_fade_time()
    {
        Tap(); Draw(); Draw(); _s.Clear(_now); Wait(20_000); _s.Tick(_now); _s.Undo(_now);
        Assert.Equal(2, _s.Document.Strokes.Count);
        Assert.All(_s.Document.Strokes, s => Assert.Equal(1, s.Opacity(_now)));
    }

    [Fact] public void Undo_skips_marks_that_faded()
    {
        Tap(); _s.Style = _s.Style with { FadeAfter = null };
        Draw();
        _s.Style = _s.Style with { FadeAfter = TimeSpan.FromSeconds(1) };
        Draw(); Wait(1000); _s.Tick(_now); _s.Undo(_now);
        Assert.Empty(_s.Document.Strokes);
        _s.Undo(_now); // nothing left; must not throw or resurrect the faded mark
        Assert.Empty(_s.Document.Strokes);
    }

    [Fact] public void Drawing_after_undo_drops_redo()
    {
        Tap(); Draw(); _s.Undo(_now); Stroke kept = Draw(); _s.Redo(_now);
        Assert.Equal([kept], _s.Document.Strokes);
    }

    [Fact] public void Restored_marks_keep_their_drawing_order()
    {
        _s.Freeze(_now); Stroke a = Draw(), b = Draw();
        _s.Clear(_now); Stroke c = Draw();
        _s.Undo(_now); _s.Undo(_now); // c, then the clear
        Assert.Equal([a, b], _s.Document.Strokes);
        _s.Redo(_now); _s.Redo(_now);
        Assert.Equal([c], _s.Document.Strokes);
    }

    [Fact] public void Live_marks_can_be_undone_after_freezing()
    {
        Tap(); Draw(); _s.Freeze(_now); _s.Undo(_now);
        Assert.Empty(_s.Document.Strokes);
    }

    // --- Smoothing

    [Fact] public void Ink_ends_exactly_where_the_mouse_did()
    {
        Tap(); Stroke s = Draw();
        Assert.Equal(new InkPoint(50, 50), s.Points[^1]);
    }

    [Fact] public void Smoothing_removes_wobble()
    {
        var f = new OneEuroFilter();
        double worst = 0;
        for (int i = 0; i < 200; i++)
        {
            // Slow horizontal line, 100 px/s, shaking 2 px up and down on every sample.
            InkPoint p = f.Next(new(i * 0.8, i % 2 * 2), TimeSpan.FromMilliseconds(i * 8));
            if (i > 50) worst = Math.Max(worst, Math.Abs(p.Y - 1));
        }
        Assert.True(worst < 0.5, $"wobble left: {worst:F2} px");
    }

    [Theory] [InlineData(200)] [InlineData(1000)] [InlineData(4000)]
    public void Smoothing_never_trails_far_behind(double pixelsPerSecond)
    {
        var f = new OneEuroFilter();
        double lag = 0;
        for (int i = 0; i < 500; i++)
        {
            double t = i * 0.008, x = pixelsPerSecond * t;
            lag = x - f.Next(new(x, 0), TimeSpan.FromSeconds(t)).X;
        }
        Assert.InRange(lag, 0, 6);
    }

    [Fact] public void Repeated_timestamps_do_not_break_smoothing()
    {
        var f = new OneEuroFilter();
        f.Next(new(0, 0), TimeSpan.Zero);
        InkPoint p = f.Next(new(10, 10), TimeSpan.Zero);
        Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y));
    }
}
