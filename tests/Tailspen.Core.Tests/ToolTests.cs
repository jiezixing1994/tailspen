using Tailspen.Core;
using Xunit;

namespace Tailspen.Core.Tests;

public class ToolTests
{
    private readonly InkSession _s = new();
    private TimeSpan _now = TimeSpan.FromSeconds(100);

    private void Use(Tool tool, double size = 6, TimeSpan? fade = null) => _s.Style = new(tool, 0xFF0000, size, fade);
    private Stroke Drag(double x1, double y1, double x2, double y2, bool straight = false)
    {
        _s.PointerDown(new(x1, y1), _now);
        Stroke s = _s.ActiveStroke!;
        _s.PointerMove(new((x1 + x2) / 2, (y1 + y2) / 2), _now, straight);
        _s.PointerMove(new(x2, y2), _now, straight);
        _s.PointerUp(_now);
        return s;
    }
    private void Sweep(double x1, double y1, double x2, double y2)
    {
        Use(Tool.Eraser, 10);
        _s.PointerDown(new(x1, y1), _now);
        _s.PointerMove(new(x2, y2), _now);
        _s.PointerUp(_now);
    }

    public ToolTests() => _s.Freeze(_now); // a surface that keeps ink, so fading stays out of the way

    [Fact] public void Shapes_stretch_from_start_to_mouse()
    {
        Use(Tool.Box);
        Stroke s = Drag(10, 10, 100, 60);
        Assert.Equal([new InkPoint(10, 10)], s.Points);
        Assert.Equal(new InkPoint(100, 60), s.Tip);
    }

    [Theory]
    [InlineData(Tool.Box, 100, 60, 100, 100)] [InlineData(Tool.Ellipse, -50, 20, -50, 50)] [InlineData(Tool.Arrow, 100, 8, 100, 0)]
    public void Shift_makes_shapes_even(Tool tool, double x, double y, double wantX, double wantY)
    {
        Use(tool);
        Stroke s = Drag(0, 0, x, y, straight: true);
        Assert.Equal(wantX, s.Tip.X, 6);
        Assert.Equal(wantY, s.Tip.Y, 6);
    }

    [Theory]
    [InlineData(Tool.Box, 0, 50, true)] [InlineData(Tool.Box, 50, 50, false)]
    [InlineData(Tool.Ellipse, 50, 0, true)] [InlineData(Tool.Ellipse, 2, 2, false)]
    [InlineData(Tool.Line, 50, 50, true)] [InlineData(Tool.Line, 80, 20, false)]
    public void Eraser_touches_the_outline_only(Tool tool, double x, double y, bool hit)
    {
        Use(tool, 4);
        Assert.Equal(hit, Drag(0, 0, 100, 100).Touches(new(x, y), 6));
    }

    [Fact] public void One_sweep_of_the_eraser_is_one_undo()
    {
        Use(Tool.Line); Drag(0, 0, 0, 100); Drag(5, 0, 5, 100); Drag(500, 0, 500, 100);
        Sweep(0, 50, 5, 50);
        Assert.Single(_s.Document.Strokes);
        _s.Undo(_now);
        Assert.Equal(3, _s.Document.Strokes.Count);
    }

    [Fact] public void Steps_count_up_and_restart_after_clear()
    {
        Use(Tool.Step, 40);
        Drag(0, 0, 0, 0); Drag(100, 0, 100, 0);
        Assert.Equal([1, 2], _s.Document.Strokes.Select(s => s.Number));
        _s.Undo(_now);
        Assert.Equal(2, Drag(200, 0, 200, 0).Number);
        _s.Clear(_now);
        Assert.Equal(1, Drag(0, 0, 0, 0).Number);
    }

    [Fact] public void Text_is_added_when_typing_ends()
    {
        Use(Tool.Text, 30);
        _s.PointerDown(new(10, 10), _now);
        Assert.NotNull(_s.TypingAt);
        _s.FinishTyping("Ward here", new(150, 50), _now);
        Stroke s = Assert.Single(_s.Document.Strokes);
        Assert.Equal("Ward here", s.Text);
        Assert.True(s.Touches(new(80, 30), 2));
        Assert.False(s.Touches(new(200, 30), 2));
    }

    [Fact] public void Empty_text_leaves_nothing()
    {
        Use(Tool.Text); _s.PointerDown(new(0, 0), _now); _s.FinishTyping("  ", new(0, 0), _now);
        Assert.Empty(_s.Document.Strokes);
        Assert.Null(_s.TypingAt);
    }

    [Fact] public void Releasing_the_draw_key_while_typing_waits_for_the_text()
    {
        _s.Escape(_now); Use(Tool.Text);
        _s.DrawKeyDown(_now); _s.PointerDown(new(0, 0), _now); _now += TimeSpan.FromSeconds(5); _s.DrawKeyUp(_now);
        Assert.True(_s.IsDrawing);
        _s.FinishTyping("hi", new(20, 20), _now);
        Assert.False(_s.IsDrawing);
        Assert.Single(_s.Document.Strokes);
    }

    [Fact] public void Escape_mid_stroke_on_a_frozen_screen_waits_for_the_button()
    {
        Use(Tool.Pen); _s.PointerDown(new(0, 0), _now); _s.Escape(_now);
        Assert.Equal(Surface.Frozen, _s.Surface);
        _s.PointerUp(_now);
        Assert.Equal(Surface.Live, _s.Surface);
    }

    // --- Boards

    [Fact] public void A_board_hides_live_ink_and_brings_it_back()
    {
        _s.Escape(_now);
        Use(Tool.Pen, fade: TimeSpan.FromSeconds(3));
        _s.SetDrawing(true, _now); Drag(0, 0, 50, 50);
        _s.ToggleBoard(BoardColor.White, _now);
        Assert.Empty(_s.Document.Strokes);
        Drag(0, 0, 9, 9);
        _now += TimeSpan.FromMinutes(5); _s.Tick(_now);
        _s.ToggleBoard(BoardColor.White, _now);
        Assert.Equal(Surface.Live, _s.Surface);
        Assert.Equal(1, Assert.Single(_s.Document.Strokes).Fade(_now));
        _s.ToggleBoard(BoardColor.White, _now);
        Assert.Single(_s.Document.Strokes); // the board kept its own mark
    }

    [Fact] public void A_board_over_a_frozen_screen_returns_to_it()
    {
        Use(Tool.Pen); Drag(0, 0, 50, 50);
        _s.ToggleBoard(BoardColor.Black, _now);
        Assert.True(_s.HasFrozenScreen);
        _s.Escape(_now);
        Assert.Equal(Surface.Frozen, _s.Surface);
        Assert.Single(_s.Document.Strokes);
        _s.Escape(_now);
        Assert.Equal(Surface.Live, _s.Surface);
    }

    [Fact] public void Boards_switch_color_and_keep_separate_ink()
    {
        _s.ToggleBoard(BoardColor.White, _now); Use(Tool.Pen); Drag(0, 0, 9, 9);
        _s.ToggleBoard(BoardColor.Black, _now);
        Assert.Equal(BoardColor.Black, _s.Board);
        Assert.Empty(_s.Document.Strokes);
        _s.Escape(_now);
        Assert.Equal(Surface.Frozen, _s.Surface);
    }

    [Fact] public void A_monitor_change_closes_everything()
    {
        _s.ToggleBoard(BoardColor.White, _now);
        _s.EnvironmentChanged(_now);
        Assert.Equal(Surface.Live, _s.Surface);
        Assert.False(_s.IsDrawing);
        Assert.False(_s.HasFrozenScreen);
    }

    // --- Tool box

    [Fact] public void Each_tool_remembers_its_own_size()
    {
        var box = new ToolBox(new Settings());
        box.SetSize(12); box.Select(Tool.Highlighter); box.SetSize(50); box.Select(Tool.Pen);
        Assert.Equal(12, box.Style.Size);
        Assert.Equal(50, box.Settings.For(Tool.Highlighter).Size);
    }

    [Fact] public void The_wheel_changes_size_until_fade_time_is_asked_for()
    {
        var box = new ToolBox(new Settings());
        box.Wheel(1, _now);
        Assert.Equal(7, box.Style.Size);
        box.ToggleFadeTime(_now); box.Wheel(2, _now);
        Assert.Equal(TimeSpan.FromSeconds(4), box.Style.FadeAfter);
        Assert.Equal(7, box.Style.Size);
        _now += TimeSpan.FromSeconds(2.1); box.Wheel(1, _now);
        Assert.Equal(8, box.Style.Size);
    }

    [Theory] [InlineData(-100, 1)] [InlineData(500, 60)]
    public void Fade_time_stays_in_range(int notches, double want)
    {
        var box = new ToolBox(new Settings());
        box.ToggleFadeTime(_now); box.Wheel(notches, _now);
        Assert.Equal(want, box.Settings.FadeSeconds);
    }

    [Fact] public void Presets_restore_the_whole_look()
    {
        var box = new ToolBox(new Settings());
        box.Select(Tool.Arrow); box.SetColor(0x123456); box.SetSize(9); box.SetDashed(true); box.SetTip(LineTip.Dot); box.SetFade(false);
        InkStyle saved = box.Style;
        box.SavePreset(2);
        box.UsePreset(0);
        Assert.NotEqual(saved, box.Style);
        box.UsePreset(2);
        Assert.Equal(saved, box.Style);
    }

    [Fact] public void Colors_step_around()
    {
        var box = new ToolBox(new Settings());
        box.StepColor(-1);
        Assert.Equal(Settings.DefaultColors[^1], box.Settings.Color);
        box.StepColor(1);
        Assert.Equal(Settings.DefaultColors[0], box.Settings.Color);
    }

    // --- Settings

    [Fact] public void No_two_default_hotkeys_clash() =>
        Assert.Equal(Settings.DefaultKeys.Count, Settings.DefaultKeys.Values.Distinct().Count());

    [Fact] public void Every_command_has_a_default_hotkey() =>
        Assert.All(Enum.GetValues<Command>(), c => Assert.True(Settings.DefaultKeys.ContainsKey(c), c.ToString()));

    [Fact] public void Settings_survive_a_restart()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        var a = new Settings { Color = 0x112233, FadeSeconds = 12, DockX = 40.5, DockY = 40.5 };
        a.Keys[Command.Pen] = new(0x33, Alt: true);
        a.Presets[1] = a.Presets[1] with { Size = 11 };
        new SettingsFile(path).Save(a);
        Settings b = new SettingsFile(path).Load(out string? problem);
        Assert.Null(problem);
        Assert.Equal((0x112233u, 12, 40.5), (b.Color, b.FadeSeconds, b.DockX));
        Assert.Equal(new KeyChoice(0x33, Alt: true), b.Keys[Command.Pen]);
        Assert.Equal(11, b.Presets[1].Size);
        Assert.Equal(a.QuickColors, b.QuickColors);
    }

    [Theory] [InlineData("{ not json")] [InlineData("")] [InlineData("[]")] [InlineData("{\"Tool\":\"Laser\"}")]
    public void A_damaged_file_gives_defaults_and_is_kept(string content)
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        File.WriteAllText(path, content);
        Settings s = new SettingsFile(path).Load(out string? problem);
        Assert.NotNull(problem);
        Assert.Equal(Tool.Pen, s.Tool);
        Assert.Equal(content, File.ReadAllText(Path.ChangeExtension(path, ".broken.json")));
    }

    [Fact] public void Odd_values_are_repaired()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        File.WriteAllText(path, "{\"FadeSeconds\":9999,\"QuickColors\":[1],\"Presets\":[null],\"Keys\":null,\"Tools\":{\"Pen\":{\"Size\":-5},\"Box\":null},\"ScreenshotFolder\":null}");
        Settings s = new SettingsFile(path).Load(out string? problem);
        Assert.Null(problem);
        Assert.Equal(60, s.FadeSeconds);
        Assert.Equal(24, s.QuickColors.Count);
        Assert.Equal(5, s.Presets.Count);
        Assert.Equal(1, s.For(Tool.Pen).Size);
        Assert.Equal(6, s.For(Tool.Box).Size);
        Assert.NotEmpty(s.Keys);
        Assert.NotEmpty(s.ScreenshotFolder);
    }
}
