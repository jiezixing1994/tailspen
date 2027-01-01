using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>What hangs below the toolbar: everything about the tool in use, plus the five presets.</summary>
internal sealed class OptionsPanel : Border
{
    private readonly Controller _app;
    private readonly WrapPanel _swatches = new() { Width = 8 * 30 };
    private readonly ColorPicker _picker = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Slider _size = new(), _fade = new() { Minimum = Settings.MinFade, Maximum = Settings.MaxFade };
    private readonly TextBlock _sizeText = Theme.Text("", 12, "Quiet"), _fadeText = Theme.Text("", 12, "Quiet"), _title = Theme.Text("", 14, strong: true);
    private readonly CheckBox _fadeOn = new() { Content = Theme.Text("Fade") }, _dashed = new() { Content = Theme.Text("Dashed") };
    private readonly StackPanel _shapes = Row(), _zones = Row(), _tips = Row(), _presets = Row();
    private readonly FrameworkElement _tipsLabel = Label("Line end");
    private bool _filling;

    public OptionsPanel(Controller app)
    {
        _app = app;
        Background = Theme.Brush("Panel");
        BorderBrush = Theme.Brush("Line");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(18);
        Padding = new Thickness(18, 14, 18, 16);
        HorizontalAlignment = HorizontalAlignment.Center;

        foreach (Tool shape in new[] { Tool.Line, Tool.Box, Tool.Ellipse })
            _shapes.Children.Add(Choice(shape, "shape", Icons.Show(shape switch { Tool.Line => Icons.Line, Tool.Box => Icons.Box, _ => Icons.Ellipse }, 18), shape.Name(), () => app.Use(shape)));
        foreach (Tool zone in new[] { Tool.GroundCircle, Tool.GroundPath })
            _zones.Children.Add(Choice(zone, "zone", Icons.Show(Toolbar.IconOf(zone), 18), zone.Name(), () => app.Use(zone)));
        foreach (LineTip tip in Enum.GetValues<LineTip>())
            _tips.Children.Add(Choice(tip, "tip", TipPicture(tip), TipName(tip), () => app.Tools.SetTip(tip)));

        _size.ValueChanged += (_, _) => { if (!_filling) app.Tools.SetSize(_size.Value); };
        _fade.ValueChanged += (_, _) => { if (!_filling) app.Tools.SetFadeSeconds(Math.Round(_fade.Value * 2) / 2); };
        _fadeOn.Click += (_, _) => app.Tools.SetFade(_fadeOn.IsChecked == true);
        _dashed.Click += (_, _) => app.Tools.SetDashed(_dashed.IsChecked == true);
        _picker.Picked += rgb => app.Tools.SetColor(rgb); // Tools is replaced when settings are reset

        var tool = new StackPanel { Width = 264, Margin = new Thickness(0, 0, 26, 0) };
        tool.Children.Add(_title);
        _shapes.Margin = _zones.Margin = new Thickness(-4, 9, 0, 0);
        _tips.Margin = new Thickness(-4, 0, 0, 0);
        tool.Children.Add(_shapes);
        tool.Children.Add(_zones);
        tool.Children.Add(Pair("Size", _sizeText));
        tool.Children.Add(_size);
        tool.Children.Add(_dashed);
        tool.Children.Add(_tipsLabel);
        tool.Children.Add(_tips);
        _fadeOn.Margin = new Thickness(0, 10, 0, 0);
        tool.Children.Add(_fadeOn);
        tool.Children.Add(_fadeText);
        tool.Children.Add(_fade);

        var color = new StackPanel();
        color.Children.Add(_swatches);
        color.Children.Add(_picker);

        var top = Row();
        top.Children.Add(tool);
        top.Children.Add(color);
        var all = new StackPanel();
        all.Children.Add(top);
        all.Children.Add(new Border { Height = 1, Background = Theme.Brush("Line"), Margin = new Thickness(0, 14, 0, 12) });
        var saved = new DockPanel();
        TextBlock how = Theme.Text("Right-click one to save", 12, "Quiet");
        DockPanel.SetDock(how, Dock.Right);
        saved.Children.Add(how);
        saved.Children.Add(_presets);
        all.Children.Add(saved);
        Child = all;
        Refresh();
    }

    public void Refresh()
    {
        _filling = true;
        Tool tool = _app.Tools.Tool;
        ToolSettings now = _app.Tools.Current;
        (double min, double max, _) = tool.Sizes();
        bool shape = tool is Tool.Line or Tool.Box or Tool.Ellipse;
        _title.Text = shape ? "Shapes" : tool.Name();
        _shapes.Visibility = Show(shape);
        Check(_shapes, tool);
        _zones.Visibility = Show(tool.IsOnGround());
        Check(_zones, tool);

        _size.Minimum = min;
        _size.Maximum = max;
        _size.Value = now.Size;
        _sizeText.Text = $"{now.Size:0} px";
        _dashed.Visibility = Show(tool.CanDash());
        _dashed.IsChecked = now.Dashed;
        _tips.Visibility = _tipsLabel.Visibility = Show(tool.CanHaveTip());
        Check(_tips, now.Tip);
        _fadeOn.Visibility = _fadeText.Visibility = _fade.Visibility = Show(tool != Tool.Eraser);
        _fadeOn.IsChecked = _app.Settings.Fade;
        _fade.IsEnabled = _app.Settings.Fade;
        _fade.Value = _app.Settings.FadeSeconds;
        _fadeText.Text = _app.Settings.Fade ? $"Gone after {_app.Settings.FadeSeconds.ToString("0.#", CultureInfo.CurrentCulture)} s" : "Marks stay until cleared";

        FillSwatches();
        _picker.Show(_app.Settings.Color);
        FillPresets();
        _filling = false;
    }

    private void FillSwatches()
    {
        _swatches.Children.Clear();
        foreach (uint rgb in _app.Settings.QuickColors)
        {
            bool chosen = rgb == _app.Settings.Color;
            var dot = new Ellipse { Width = 20, Height = 20, Fill = Theme.Ink(rgb), Stroke = Theme.Brush("Line"), StrokeThickness = 1 };
            var ring = new Ellipse { Width = 27, Height = 27, Stroke = chosen ? Theme.Brush("Text") : Brushes.Transparent, StrokeThickness = 2, Fill = Brushes.Transparent };
            var cell = new Grid { Width = 30, Height = 30, Cursor = Cursors.Hand, Background = Brushes.Transparent };
            cell.Children.Add(ring);
            cell.Children.Add(dot);
            cell.MouseLeftButtonDown += (_, e) => { _app.Tools.SetColor(rgb); e.Handled = true; };
            _swatches.Children.Add(cell);
        }
    }

    private void FillPresets()
    {
        _presets.Children.Clear();
        TextBlock name = Theme.Text("Presets", 12, "Quiet");
        name.Margin = new Thickness(0, 0, 12, 0);
        _presets.Children.Add(name);
        for (int i = 0; i < _app.Settings.Presets.Count; i++)
        {
            int index = i;
            Preset p = _app.Settings.Presets[i];
            var face = Row();
            face.Children.Add(Theme.Text($"{i + 1}", 12, "Quiet"));
            FrameworkElement icon = Icons.Show(Toolbar.IconOf(p.Tool), 18, Theme.Ink(p.Color));
            icon.Margin = new Thickness(7, 0, 0, 0);
            face.Children.Add(icon);
            string key = _app.Settings.Keys[Command.Preset1 + i].Name();
            var use = new Button
            {
                Content = face, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 6, 0), Focusable = false,
                ToolTip = $"{p.Tool.Name()}, {p.Size:0} px  ({key})\nRight-click to save the current tool here",
            };
            use.Click += (_, _) =>
            {
                _app.Tools.UsePreset(index);
                if (!_app.Session.IsDrawing) _app.Session.SetDrawing(true, _app.Now);
            };
            use.MouseRightButtonUp += (_, e) => { _app.Tools.SavePreset(index); e.Handled = true; };
            _presets.Children.Add(use);
        }
    }

    private static RadioButton Choice(object value, string group, UIElement face, string name, Action chosen)
    {
        var b = new RadioButton { Style = Theme.Style("Choice"), GroupName = group, Content = face, ToolTip = name, Tag = value, Focusable = false };
        b.Click += (_, _) => chosen();
        return b;
    }

    private static void Check(StackPanel row, object value)
    {
        foreach (RadioButton b in row.Children) b.IsChecked = b.Tag.Equals(value);
    }

    private static string TipName(LineTip tip) => tip switch
    {
        LineTip.None => "Plain", LineTip.OpenArrow => "Open arrow", LineTip.DoubleArrow => "Arrow at both ends", _ => tip.ToString(),
    };

    private static UIElement TipPicture(LineTip tip)
    {
        string path = tip switch
        {
            LineTip.None => "M2 8H20", LineTip.Arrow => "M2 8H13 M12 3.500 20 8 12 12.500Z", LineTip.OpenArrow => "M2 8H20 M14 3 20 8 14 13",
            LineTip.DoubleArrow => "M8 8H14 M14 4 20 8 14 12Z M8 4 2 8 8 12Z", LineTip.Dot => "M2 8H14 M14 8a3 3 0 1 0 6 0a3 3 0 1 0-6 0Z", _ => "M2 8H19 M19 3V13",
        };
        return new Path
        {
            Data = Geometry.Parse(path), Stroke = Theme.Brush("Text"), Fill = tip is LineTip.OpenArrow or LineTip.None or LineTip.Bar ? null : Theme.Brush("Text"),
            StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 22, Height = 16,
        };
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal };
    private static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Label(string text)
    {
        TextBlock t = Theme.Text(text, 12, "Quiet");
        t.Margin = new Thickness(0, 10, 0, 4);
        return t;
    }

    private static DockPanel Pair(string name, TextBlock value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(value, Dock.Right);
        row.Children.Add(value);
        row.Children.Add(Theme.Text(name, 12, "Quiet"));
        return row;
    }
}
