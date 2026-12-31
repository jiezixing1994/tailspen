using Tailspen.Core;
using Xunit;

namespace Tailspen.Core.Tests;

public class DockingTests
{
    private static readonly Area Screen = new(1920, 0, 1920, 1040); // a second monitor with a taskbar

    [Theory]
    [InlineData(2880, 30, DockEdge.Top)]
    [InlineData(2880, 1030, DockEdge.Bottom)]
    [InlineData(1930, 500, DockEdge.Left)]
    [InlineData(3830, 500, DockEdge.Right)]
    [InlineData(1925, 20, DockEdge.Left)] // in a corner the nearest edge wins
    [InlineData(2880, 500, null)]
    public void A_dragged_toolbar_snaps_to_a_near_edge(double x, double y, DockEdge? expected) =>
        Assert.Equal(expected, Docking.EdgeNear(new(x, y), Screen, 60));

    [Theory]
    [InlineData(DockEdge.Top, 2480, 0)]
    [InlineData(DockEdge.Bottom, 2480, 960)]
    [InlineData(DockEdge.Left, 1920, 460)]
    [InlineData(DockEdge.Right, 3040, 460)]
    public void At_an_edge_the_window_touches_it(DockEdge edge, double x, double y) =>
        Assert.Equal(new InkPoint(x, y), Docking.Corner(edge, true, new(2880, 500), 35, 800, 80, Screen));

    [Theory]
    [InlineData(DockEdge.Top)]
    [InlineData(DockEdge.Bottom)]
    public void Opening_options_does_not_move_a_bar_in_the_middle(DockEdge back)
    {
        double Bar(double height)
        {
            double top = Docking.Corner(back, false, new(2880, 500), 35, 800, height, Screen).Y;
            return back == DockEdge.Top ? top + 35 : top + height - 35;
        }
        Assert.Equal(Bar(80), Bar(400));
    }

    [Fact]
    public void The_window_stays_on_its_monitor() =>
        Assert.Equal(new InkPoint(3040, 0), Docking.Corner(DockEdge.Top, true, new(3830, 10), 35, 800, 80, Screen));

    [Theory]
    [InlineData(DockEdge.Top, true, DockEdge.Left)]
    [InlineData(DockEdge.Bottom, true, DockEdge.Left)]
    [InlineData(DockEdge.Right, false, DockEdge.Top)]
    [InlineData(DockEdge.Right, true, DockEdge.Right)]
    [InlineData(null, true, null)]
    public void The_switch_turns_the_toolbar(DockEdge? from, bool upright, DockEdge? to)
    {
        var settings = new Settings { Dock = from };
        settings.TurnDock(upright, new(2880, 500));
        Assert.Equal(to, settings.Dock);
        Assert.Equal(upright, settings.IsDockUpright);
    }

    [Fact]
    public void The_place_survives_a_restart()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        var settings = new Settings { Dock = null, DockUpright = true };
        settings.DockAt(new(300, 400));
        new SettingsFile(path).Save(settings);
        Settings back = new SettingsFile(path).Load(out _);
        Assert.Equal((null, true, 300, 400), (back.Dock, back.IsDockUpright, back.DockX, back.DockY));
    }
}
