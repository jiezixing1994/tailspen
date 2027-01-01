using Xunit;

namespace Tailspen.Core.Tests;

public sealed class GroundZoneTests : IDisposable
{
    private static readonly Area Screen = new(100, 50, 1920, 1080);
    private static readonly GroundView View = GroundView.League(Screen);
    private static readonly InkPoint Middle = new(1060, 590);
    private readonly InkSession _s = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("tailspen").FullName;

    public GroundZoneTests() => _s.Freeze(default);
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Stroke Drag(Tool tool, InkPoint from, InkPoint to, double size = 200, bool shift = false)
    {
        _s.Style = new(tool, 0xFF0000, size, null);
        _s.PointerDown(from, default, View);
        Stroke s = _s.ActiveStroke!;
        _s.PointerMove(to, default, shift);
        _s.PointerUp(default);
        return s;
    }

    private static double Width(IEnumerable<InkPoint> p) => p.Max(q => q.X) - p.Min(q => q.X);
    private static double Height(IEnumerable<InkPoint> p) => p.Max(q => q.Y) - p.Min(q => q.Y);

    [Theory]
    [InlineData(100, 50, 56)] [InlineData(2020, 50, 56)] [InlineData(100, 1130, 56)] [InlineData(2020, 1130, 56)] [InlineData(700, 300, 90)]
    public void Screen_to_ground_and_back_is_the_same_place(double x, double y, double tilt)
    {
        GroundView view = View with { Tilt = tilt };
        InkPoint back = view.ToScreen(view.ToGround(new(x, y)));
        Assert.Equal(x, back.X, 6);
        Assert.Equal(y, back.Y, 6);
    }

    /// <summary>A ring League drew on the ground in Z's reference picture: 715 wide and 624 high in a crop enlarged 8 times.</summary>
    [Fact] public void A_circle_has_the_shape_of_a_ring_League_draws()
    {
        GroundView view = GroundView.League(new(18, 22, 548, 280));
        InkPoint[] ring = GroundZone.Outline(view, Tool.GroundCircle, new(314, 185), new(314 + 715 / 16.0, 185), 10);
        Assert.InRange(Height(ring) / Width(ring) / (624 / 715.0), 0.97, 1.03);
    }

    [Theory] [InlineData(56)] [InlineData(90)]
    public void A_click_makes_a_circle_as_wide_as_the_size(double tilt)
    {
        InkPoint[] ring = GroundZone.Outline(View with { Tilt = tilt }, Tool.GroundCircle, Middle, new(Middle.X + 3, Middle.Y + 3), 200);
        Assert.InRange(Width(ring), 199, 202);
        Assert.InRange(Height(ring), tilt == 90 ? 199 : 163, tilt == 90 ? 201 : 169);
    }

    [Fact] public void The_same_size_looks_smaller_and_flatter_far_away()
    {
        InkPoint[] far = Drag(Tool.GroundCircle, new(1060, 120), new(1060, 120)).ZoneEdge(false), near = Drag(Tool.GroundCircle, new(1060, 1000), new(1060, 1000)).ZoneEdge(false);
        Assert.True(Width(far) < Width(near) * 0.8);
        Assert.True(Height(far) / Width(far) < Height(near) / Width(near) - 0.1);
    }

    [Theory] [InlineData(1300, 590)] [InlineData(1060, 300)] [InlineData(800, 900)]
    public void The_edge_of_a_circle_stays_under_the_mouse(double x, double y)
    {
        Stroke s = Drag(Tool.GroundCircle, Middle, new(x, y), shift: true);
        Assert.Equal(new InkPoint(x, y), s.Tip);
        Assert.True(s.Touches(new(x, y), 2));
    }

    [Fact] public void A_path_has_its_width_and_covers_both_ends()
    {
        InkPoint[] edge = Drag(Tool.GroundPath, new(860, 590), new(1260, 590), 100).ZoneEdge(false);
        Assert.InRange(Width(edge), 490, 510);
        Assert.InRange(Height(edge), 80, 87);
    }

    [Fact] public void A_path_ignores_Shift_because_Shift_picks_the_tool() =>
        Assert.Equal(new InkPoint(1300, 620), Drag(Tool.GroundPath, Middle, new(1300, 620), shift: true).Tip);

    [Fact] public void The_rim_lies_inside_and_never_turns_over()
    {
        foreach (double size in new[] { 20.0, 200, 1200 })
        {
            Stroke s = Drag(Tool.GroundCircle, Middle, Middle, size);
            Assert.InRange(Width(s.ZoneEdge(true)) / Width(s.ZoneEdge(false)), 0.7, 0.99);
        }
    }

    [Theory] [InlineData(100, 1130, 2020, 50)] [InlineData(1060, 590, 1060, -1100)] [InlineData(1060, 590, 5000, 2200)]
    public void Zones_past_the_horizon_or_behind_the_camera_stay_finite(double x1, double y1, double x2, double y2)
    {
        foreach (Tool tool in new[] { Tool.GroundCircle, Tool.GroundPath })
            Assert.All(Drag(tool, new(x1, y1), new(x2, y2)).ZoneEdge(false), p => Assert.True(Math.Abs(p.X) < 1e6 && Math.Abs(p.Y) < 1e6));
    }

    [Fact] public void The_eraser_takes_a_zone_at_its_edge_and_not_inside()
    {
        Stroke s = Drag(Tool.GroundCircle, Middle, new(1260, 590));
        Assert.True(s.Touches(new(1262, 590), 10));
        Assert.False(s.Touches(Middle, 10));
        Assert.False(s.Touches(new(1290, 590), 10));
    }

    [Fact] public void A_zone_beside_a_monitor_is_not_on_it() =>
        Assert.False(Drag(Tool.GroundCircle, Middle, new(1260, 590), 1200).Overlaps(1300, 0, 1920, 1080));

    [Fact] public void A_board_has_no_ground()
    {
        _s.ToggleBoard(BoardColor.White, default);
        InkPoint[] ring = Drag(Tool.GroundCircle, Middle, new(1260, 590)).ZoneEdge(false);
        Assert.Equal(Width(ring), Height(ring), 3);
    }

    [Fact] public void Only_files_with_zones_need_the_new_tailspen()
    {
        string path = Path.Combine(_folder, "a-1.json");
        Stroke zone = Drag(Tool.GroundPath, Middle, new(1260, 590)), pen = Drag(Tool.Pen, Middle, new(1260, 590));
        ReplayFiles.Save(path, [zone, pen], TimeSpan.FromSeconds(1), null);
        Assert.StartsWith("{\"Format\":2,", File.ReadAllText(path));
        IReadOnlyList<Stroke> back = ReplayFiles.Load(path).Strokes;
        Assert.Equal(zone.ZoneEdge(false)[7].X, back[0].ZoneEdge(false)[7].X, 0.2);
        Assert.True(back[0].IsCopyOf(zone));
        Assert.Null(back[1].Ground);
        ReplayFiles.Save(path, [pen], TimeSpan.FromSeconds(1), null);
        Assert.StartsWith("{\"Format\":1,", File.ReadAllText(path));
    }

    [Fact] public void Marks_of_every_size_a_tool_offers_come_back()
    {
        string path = Path.Combine(_folder, "a-1.json");
        List<Stroke> all = [];
        foreach (Tool tool in Enum.GetValues<Tool>().Where(t => t is not (Tool.Eraser or Tool.Text)))
            all.AddRange([Drag(tool, Middle, new(1260, 590), tool.Sizes().Min), Drag(tool, Middle, new(1260, 590), tool.Sizes().Max)]);
        ReplayFiles.Save(path, all, TimeSpan.FromSeconds(1), null);
        Assert.Equal(all.Select(s => s.Style), ReplayFiles.Load(path).Strokes.Select(s => s.Style));
    }

    [Theory] [InlineData("\"Tilt\":56", "\"Tilt\":5")] [InlineData("\"Ground\"", "\"Other\"")]
    public void A_zone_without_a_usable_camera_counts_as_damaged(string good, string bad)
    {
        string path = Path.Combine(_folder, "a-1.json");
        ReplayFiles.Save(path, [Drag(Tool.GroundCircle, Middle, new(1260, 590))], TimeSpan.FromSeconds(1), null);
        string text = File.ReadAllText(path);
        Assert.Contains(good, text);
        File.WriteAllText(path, text.Replace(good, bad));
        Assert.Empty(ReplayFiles.Load(path).Strokes);
        Assert.True(File.Exists(Path.ChangeExtension(path, ".broken")));
    }

    [Fact] public void A_new_tool_does_not_take_a_key_the_user_gave_away()
    {
        var settings = new Settings();
        KeyChoice key = settings.Keys[Command.GroundCircle];
        settings.Keys.Remove(Command.GroundCircle);
        settings.Keys[Command.Pen] = key;
        settings.Repair();
        Assert.Equal(key, settings.Keys[Command.Pen]);
        Assert.Equal(key with { Alt = true }, settings.Keys[Command.GroundCircle]);
    }
}
