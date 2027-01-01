using Xunit;

namespace Tailspen.Core.Tests;

public class ReplayInkTests
{
    private readonly InkSession _s = new();
    private readonly InkDocument _ink = new(fades: false, replay: true);
    private TimeSpan _now = TimeSpan.FromMinutes(1); // the computer's clock, which must not matter to the marks

    private static TimeSpan Sec(double s) => TimeSpan.FromSeconds(s);

    public ReplayInkTests() => Assert.True(_s.UseReplay(_ink, _now));

    private void Go(double time, bool running = true) => _s.SetReplayTime(Sec(time), running);

    private void Draw(double y = 0, Tool tool = Tool.Arrow, double? fade = 3, double? until = null)
    {
        _s.Style = new InkStyle(tool, 0xFF0000, 6, fade is { } f ? Sec(f) : null);
        if (_s.Surface == Surface.Live) _s.SetDrawing(true, _now);
        _s.PointerDown(new(0, y), _now);
        _s.PointerMove(new(100, y), _now);
        if (until is { } u) Go(u);
        _s.PointerUp(_now);
        if (_s.Surface == Surface.Live) _s.SetDrawing(false, _now);
    }

    private int Visible => _s.Document.Strokes.Count;

    [Fact]
    public void A_mark_fades_on_the_replay_clock_and_returns_after_a_rewind()
    {
        Go(754);
        Draw();
        Go(756.8);
        Assert.Equal(1, Visible);
        Assert.InRange(_ink.Fade(_ink.Strokes[0], _now), 0.3, 0.5);
        Go(757);
        Assert.Equal(0, Visible);
        Go(700);
        Assert.Equal(0, Visible);
        Go(753.8);
        Assert.Equal(1, Visible);
        Go(1000);
        Assert.Equal(0, Visible);
    }

    [Fact]
    public void Nothing_fades_while_the_replay_is_paused()
    {
        Go(10, running: false);
        Draw();
        _now += TimeSpan.FromHours(1);
        _s.Tick(_now);
        Go(10, running: false);
        Assert.Equal(1, Visible);
        Go(12.9);
        Assert.InRange(_ink.Fade(_ink.Strokes[0], _now), 0.1, 0.3);
        Go(12.9, running: false);
        Assert.Equal(1, _ink.Fade(_ink.Strokes[0], _now));
    }

    [Fact]
    public void A_mark_drawn_while_playing_lasts_from_its_start_until_the_fade_time_after_its_end()
    {
        Go(10);
        Draw(until: 14);
        Assert.Equal((Sec(10), Sec(17)), (_ink.All[0].From, _ink.All[0].Until));
    }

    [Fact]
    public void Rewinding_during_a_mark_keeps_it_visible()
    {
        Go(10);
        Draw(until: 5);
        Assert.Equal((Sec(5), Sec(13)), (_ink.All[0].From, _ink.All[0].Until));
    }

    [Fact]
    public void Clear_and_erase_leave_other_moments_alone()
    {
        Go(10); Draw();
        Go(20); Draw();
        _s.Clear(_now);
        Assert.Equal(0, Visible);
        Go(10);
        Assert.Equal(1, Visible);
        _s.SetDrawing(true, _now);
        _s.Style = _s.Style with { Tool = Tool.Eraser };
        _s.PointerDown(new(50, 0), _now);
        _s.PointerUp(_now);
        Assert.Empty(_ink.All);
    }

    [Fact]
    public void Undo_brings_back_a_mark_erased_twice_in_one_sweep()
    {
        Go(300);
        Draw(tool: Tool.Step, fade: null);
        Go(1200);
        _s.SetDrawing(true, _now);
        _s.Style = _s.Style with { Tool = Tool.Eraser };
        _s.PointerDown(new(0, 0), _now);
        Go(900); // the replay went back during the sweep
        _s.PointerMove(new(1, 0), _now);
        _s.PointerUp(_now);
        Assert.Equal(Sec(900), _ink.All[0].Until);
        Assert.True(_s.Undo(_now));
        Assert.Null(_ink.All[0].Until);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Taking_away_an_old_mark_that_stays_only_ends_it_there(bool erase)
    {
        Go(300);
        Draw(tool: Tool.Step, fade: null);
        Go(1200);
        Assert.Equal(1, Visible);
        if (erase)
        {
            _s.SetDrawing(true, _now);
            _s.Style = _s.Style with { Tool = Tool.Eraser };
            _s.PointerDown(new(0, 0), _now);
            Assert.Equal(0, Visible);
            _s.PointerUp(_now);
        }
        else _s.Clear(_now);
        Go(1201);
        Assert.Equal(0, Visible);
        Go(400);
        Assert.Equal(1, Visible);
        Go(1250);
        _now += TimeSpan.FromMinutes(5);
        Assert.True(_s.Undo(_now));
        Assert.Equal(1, Visible);
        Assert.Null(_ink.All[0].Until);
        _s.Redo(_now);
        Assert.Equal(Sec(1200), _ink.All[0].Until);
    }

    [Fact]
    public void Undo_takes_what_is_visible_even_if_something_else_was_drawn_later()
    {
        Go(20); Draw(y: 1);
        Go(10); Draw(y: 2);
        _now += TimeSpan.FromMinutes(1);
        Go(20);
        Assert.True(_s.Undo(_now));
        Assert.Equal(2, Assert.Single(_ink.All).Points[0].Y);
        Go(500);
        _now += TimeSpan.FromMinutes(1);
        Assert.False(_s.Undo(_now));
        Assert.Single(_ink.All);
        Go(20);
        _s.Redo(_now);
        Assert.Equal(1, Visible);
    }

    [Fact]
    public void Undo_still_reaches_a_mark_that_has_just_faded()
    {
        Go(10); Draw();
        _now += Sec(5);
        Go(15);
        Assert.Equal(0, Visible);
        Assert.True(_s.Undo(_now));
        Assert.Empty(_ink.All);
    }

    [Fact]
    public void Undoing_a_clear_brings_everything_back_in_order()
    {
        Go(10); Draw(y: 1); Draw(y: 2); Draw(y: 3);
        _s.Clear(_now);
        _s.Undo(_now);
        Assert.Equal([1, 2, 3], _ink.Strokes.Select(s => s.Points[0].Y));
    }

    [Fact]
    public void A_frozen_screen_holds_its_moment_and_its_marks_belong_to_it()
    {
        Go(10); Draw();
        Go(12.9);
        _s.Freeze(_now);
        Go(50);
        Assert.Equal(1, Visible);
        Assert.Equal(1, _ink.Fade(_ink.Strokes[0], _now));
        Draw(y: 5, fade: null);
        Assert.Equal(2, Visible);
        _s.Escape(_now);
        Go(50);
        Assert.Equal(0, Visible);
        Go(13.5);
        Assert.Equal(5, Assert.Single(_s.Document.Strokes).Points[0].Y);
        Assert.Equal(Sec(12.9) + InkDocument.StillShow, _ink.All[1].Until);
    }

    [Fact]
    public void Marks_survive_a_board()
    {
        Go(10); Draw();
        _s.ToggleBoard(BoardColor.White, _now);
        Draw(y: 9);
        Go(11);
        _s.ToggleBoard(BoardColor.White, _now);
        Assert.Equal(0, Assert.Single(_s.Document.Strokes).Points[0].Y);
        Assert.Single(_ink.All);
    }

    [Fact]
    public void Changing_documents_waits_for_a_mark_a_still_and_a_board()
    {
        _s.SetDrawing(true, _now);
        _s.PointerDown(new(0, 0), _now);
        Assert.False(_s.UseReplay(null, _now));
        _s.PointerUp(_now);
        _s.Freeze(_now);
        Assert.False(_s.UseReplay(null, _now));
        _s.Escape(_now);
        _s.ToggleBoard(BoardColor.Black, _now);
        Assert.False(_s.UseReplay(null, _now));
        _s.Escape(_now);
        Assert.True(_s.UseReplay(null, _now));
        Assert.False(_s.LiveInk.IsReplay);
        Assert.Empty(_s.LiveInk.Strokes);
    }

    [Fact]
    public void Ordinary_marks_keep_fading_behind_a_replay()
    {
        _s.UseReplay(null, _now);
        Draw();
        _s.UseReplay(_ink, _now);
        Assert.Equal(0, Visible);
        _s.UseReplay(null, _now + Sec(10));
        Assert.Equal(0, Visible);
    }

    [Fact]
    public void Going_to_a_drawing_shows_all_of_it()
    {
        foreach (double t in new[] { 10, 10.5, 10.8, 11.5, 40 }) { Go(t); Draw(fade: 1); }
        IReadOnlyList<TimeSpan> moments = Moments.Of(_ink.All);
        Assert.Equal([Sec(10.8), Sec(11.5), Sec(40)], moments);
        Go(10.8, running: false);
        Assert.True(Visible >= 3);
        Assert.Equal(1, Moments.Find(moments, Sec(10.8), 1));
        Assert.Equal(-1, Moments.Find(moments, Sec(10.8), -1));
        Assert.Equal(1, Moments.Find(moments, Sec(30), -1));
        Assert.Equal(-1, Moments.Find(moments, Sec(40), 1));
    }

    [Fact]
    public void Loaded_marks_lie_below_those_already_drawn()
    {
        Go(10); Draw(y: 1);
        _ink.Load([new Stroke(-1, _s.Style, [new(0, 7)], new(9, 7), Sec(9), Sec(12))]);
        Go(10.1);
        Assert.Equal([7, 1], _ink.Strokes.Select(s => s.Points[0].Y));
        _s.Undo(_now);
        Assert.Equal(7, Assert.Single(_ink.All).Points[0].Y);
    }

    [Fact]
    public void Clearing_a_staying_mark_twice_shortens_it_twice_and_undo_goes_back_step_by_step()
    {
        Go(300); Draw(tool: Tool.Step, fade: null);
        Go(1200); _s.Clear(_now);
        Go(400); _s.Clear(_now);
        Assert.Equal(Sec(400), Assert.Single(_ink.All).Until);
        _now += TimeSpan.FromMinutes(1);
        Go(1250);
        Assert.False(_s.Undo(_now)); // would only change something out of sight
        Go(500);
        Assert.True(_s.Undo(_now));
        Assert.Equal((1, Sec(1200)), (Visible, _ink.All[0].Until!.Value));
        Go(1250);
        _now += TimeSpan.FromMinutes(1);
        Assert.True(_s.Undo(_now));
        Assert.Equal(1, Visible);
    }

    [Fact]
    public void Undo_and_redo_at_changing_moments_never_double_or_lose_a_mark()
    {
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var session = new InkSession();
            var ink = new InkDocument(false, replay: true);
            TimeSpan now = TimeSpan.Zero;
            session.UseReplay(ink, now);
            session.SetDrawing(true, now);
            var made = new HashSet<Stroke>();
            int undos = 0;
            for (int i = 0; i < 60; i++)
            {
                now += Sec(random.Next(15));
                session.SetReplayTime(Sec(10 + random.Next(8)), false);
                session.Style = new InkStyle(random.Next(4) == 0 ? Tool.Eraser : Tool.Arrow, 0, 6, random.Next(3) == 0 ? null : Sec(3));
                switch (random.Next(6))
                {
                    case 0: session.Undo(now); undos++; break;
                    case 1: session.Redo(now); break;
                    case 2: session.Clear(now); break;
                    default:
                        session.PointerDown(new(0, random.Next(30)), now);
                        session.PointerMove(new(50, random.Next(30)), now);
                        session.PointerUp(now);
                        break;
                }
                made.UnionWith(ink.All);
                Assert.Equal(ink.All.Count, ink.All.Distinct().Count());
                Assert.Equal(ink.All.OrderBy(s => s.Id), ink.All);
                Assert.Equal(ink.All.Where(s => s.IsAt(ink.Time)), ink.Strokes);
            }
            Assert.True(undos > 0 && made.Count > 0);
        }
    }

    [Fact]
    public void Text_belongs_to_the_moment_it_was_begun()
    {
        Go(10);
        _s.SetDrawing(true, _now);
        _s.Style = new InkStyle(Tool.Text, 0, 30, Sec(3));
        _s.PointerDown(new(5, 5), _now);
        Go(18);
        _s.FinishTyping("here", new(60, 40), _now);
        Assert.Equal((Sec(10), Sec(21)), (_ink.All[0].From, _ink.All[0].Until));
    }
}
