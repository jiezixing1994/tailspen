using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tailspen.Core;

/// <summary>A mark as it stands in a file. Points are x, y, x, y and so on, to a tenth of a pixel. Times are replay seconds.</summary>
internal sealed record SavedMark(Tool Tool, uint Color, double Size, double? Fade, bool Dashed, LineTip Tip, double[] Points, double[] End, double From, double? Until, string? Text, int Number, GroundView? Ground = null)
{
    public static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>False if the file was damaged or changed by hand.</summary>
    public static bool IsGood(SavedMark? m) =>
        m is { Points.Length: >= 2, End.Length: 2 } && m.Points.Length % 2 == 0 && m.Points.Concat(m.End).All(v => Math.Abs(v) < 1e6) &&
        Enum.IsDefined(m.Tool) && m.Tool != Tool.Eraser && Enum.IsDefined(m.Tip) && m.Size is > 0 and < 10000 &&
        Math.Abs(m.From) < 1e6 && Math.Abs(m.Until ?? 0) < 1e6 && m.Fade is null or (> 0 and < 1e6) && (m.Tool == Tool.Text) == (m.Text is not null) &&
        m.Tool.IsOnGround() == (m.Ground is not null) && (m.Ground is not { } ground || ground.IsGood);

    public static SavedMark Write(Stroke s) => new(s.Style.Tool, s.Style.ColorRgb, s.Style.Size, s.Style.FadeAfter?.TotalSeconds, s.Style.Dashed, s.Style.Tip,
        [.. s.Points.SelectMany(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1) })], [Math.Round(s.Tip.X, 1), Math.Round(s.Tip.Y, 1)],
        s.From.TotalSeconds, s.Until?.TotalSeconds, s.Text, s.Number, s.Ground);

    public Stroke ToStroke(long id) => new(id,
        new InkStyle(Tool, Color & 0xFFFFFF, Size, Fade is { } f ? TimeSpan.FromSeconds(f) : null, Dashed, Tip),
        Points.Chunk(2).Select(p => new InkPoint(p[0], p[1])), new InkPoint(End[0], End[1]),
        TimeSpan.FromSeconds(From), Until is { } u ? TimeSpan.FromSeconds(u) : null) { Text = Text, Number = Number, Ground = Ground };
}
