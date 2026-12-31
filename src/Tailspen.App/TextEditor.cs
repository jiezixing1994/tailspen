using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// The box for typing on the screen. The only part of tailspen that takes the keyboard; it hands it back
/// to the app that had it. Enter finishes, Shift + Enter starts a new line, Esc drops the text.
/// </summary>
internal sealed class TextEditor : Window
{
    private const int Frame = 5; // border and padding, so the text sits where it will be drawn

    private readonly TextBox _box;
    private readonly InkPoint _at;
    private readonly InkStyle _style;
    private readonly Action<string, InkPoint> _finished;
    private readonly nint _before = Native.GetForegroundWindow();
    private bool _done;

    /// <param name="finished">Gets the text, empty if dropped, and its bottom right corner on screen.</param>
    public TextEditor(InkPoint at, InkStyle style, Action<string, InkPoint> finished)
    {
        _at = at;
        _style = style;
        _finished = finished;
        Title = "tailspen text";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _box = new TextBox
        {
            Style = null, MinWidth = 60, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Theme.Ink(style.ColorRgb), CaretBrush = Theme.Ink(style.ColorRgb),
            FontFamily = Theme.Font, FontWeight = FontWeights.SemiBold,
        };
        _box.PreviewKeyDown += OnKey;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(150, 14, 16, 18)), BorderBrush = Theme.Brush("Focus"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(Frame - 1), Child = _box,
        };
        Deactivated += (_, _) => Finish(keep: true);
    }

    public void Open()
    {
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        // Twice: the first move puts it on the right monitor, which sets the scale the second one needs.
        for (int i = 0; i < 2; i++)
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _box.FontSize = _style.Size / scale;
            Native.SetWindowPos(handle, Native.HWND_TOPMOST, (int)(_at.X - Frame * scale), (int)(_at.Y - Frame * scale), 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        Show();
        Activate();
        _box.Focus();
    }

    public void Finish(bool keep)
    {
        if (_done) return;
        _done = true;
        string text = keep ? _box.Text.TrimEnd() : "";
        FormattedText size = InkLayer.Layout(text, _style.Size, Brushes.White);
        bool hadKeyboard = IsActive;
        Close();
        if (hadKeyboard && _before != 0) Native.SetForegroundWindow(_before);
        _finished(text, new InkPoint(_at.X + size.Width, _at.Y + size.Height));
    }

    /// <summary>Alt+F4 would skip <see cref="Finish"/> and leave the session waiting for text for ever.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_done) return;
        e.Cancel = true;
        Dispatcher.BeginInvoke(() => Finish(keep: true));
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Finish(keep: false);
        else if (e.Key == Key.Enter && (e.KeyboardDevice.Modifiers & ModifierKeys.Shift) != 0) _box.SelectedText = Environment.NewLine;
        else if (e.Key == Key.Enter) Finish(keep: true);
        else return;
        if (!_done) _box.CaretIndex = _box.SelectionStart + _box.SelectionLength;
        e.Handled = true;
    }
}
