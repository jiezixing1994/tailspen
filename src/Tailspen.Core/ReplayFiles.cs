using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tailspen.Core;

/// <summary>The saved drawings of one replay.</summary>
/// <param name="Window">Where League's window was. Marks are in screen pixels, so they only fit there.</param>
public sealed record SavedReplay(IReadOnlyList<Stroke> Strokes, Area? Window);

/// <summary>Keeps the drawings of each replay in a file of its own.</summary>
public sealed class ReplayFiles(string folder)
{
    private const int CurrentFormat = 1;

    /// <summary>Two lengths this close are the same replay.</summary>
    public static readonly TimeSpan LengthSlack = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>Points are x, y, x, y and so on, to a tenth of a pixel. Times are replay seconds.</summary>
    private sealed record Mark(Tool Tool, uint Color, double Size, double? Fade, bool Dashed, LineTip Tip, double[] Points, double[] End, double From, double? Until, string? Text, int Number);
    private sealed record Header(int Format);
    private sealed record Content(int Format, double Length, Area? Window, List<Mark> Marks);

    public string Folder => folder;

    /// <summary>The file for a replay: the one it already has, or a new name.</summary>
    /// <param name="fingerprint">From <see cref="ReplayState.Fingerprint"/>.</param>
    public string PathFor(string fingerprint, TimeSpan length)
    {
        if (Directory.Exists(folder))
        {
            var known = Directory.GetFiles(folder, fingerprint + "-*.json")
                .Select(path => (Path: path, Ok: double.TryParse(Path.GetFileNameWithoutExtension(path)[(fingerprint.Length + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out double s), Away: Math.Abs(s - length.TotalSeconds)))
                .Where(f => f.Ok && f.Away <= LengthSlack.TotalSeconds).OrderBy(f => f.Away).ToList();
            if (known.Count > 0) return known[0].Path;
        }
        return Path.Combine(folder, FormattableString.Invariant($"{fingerprint}-{length.TotalSeconds:0.0}.json"));
    }

    /// <summary>
    /// Empty if there is no file yet. A damaged file is set aside and counts as empty.
    /// </summary>
    /// <exception cref="IOException">The file is there but cannot be used now. Do not save over it.</exception>
    public static SavedReplay Load(string path)
    {
        if (!File.Exists(path)) return new([], null);
        string text;
        try { text = File.ReadAllText(path); }
        catch (UnauthorizedAccessException e) { throw new IOException(e.Message, e); }

        Content? content;
        try
        {
            // The number first: the rest of a newer file may not fit, and that does not make it damaged.
            if (JsonSerializer.Deserialize<Header>(text, Options)?.Format > CurrentFormat) throw new IOException("These drawings were saved by a newer tailspen.");
            content = JsonSerializer.Deserialize<Content>(text, Options);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { content = null; }
        if (content?.Marks is not { } marks || marks.Any(m => !IsGood(m)))
        {
            try { File.Move(path, Path.ChangeExtension(path, ".broken"), overwrite: true); }
            catch (UnauthorizedAccessException e) { throw new IOException(e.Message, e); }
            return new([], null);
        }
        return new([.. marks.Select((m, i) => ToStroke(m, i - marks.Count))], content.Window);
    }

    /// <summary>Writes a new file and swaps it in, so a crash cannot leave half a file.</summary>
    public static void Save(string path, IReadOnlyList<Stroke> strokes, TimeSpan length, Area? window)
    {
        if (strokes.Count == 0 && !File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string fresh = path + ".new";
        File.WriteAllText(fresh, JsonSerializer.Serialize(new Content(CurrentFormat, length.TotalSeconds, window, [.. strokes.Select(ToMark)]), Options));
        File.Move(fresh, path, overwrite: true);
    }

    private static bool IsGood(Mark? m) =>
        m is { Points.Length: >= 2, End.Length: 2 } && m.Points.Length % 2 == 0 && m.Points.Concat(m.End).All(v => Math.Abs(v) < 1e6) &&
        Enum.IsDefined(m.Tool) && m.Tool != Tool.Eraser && Enum.IsDefined(m.Tip) && m.Size is > 0 and < 1000 &&
        Math.Abs(m.From) < 1e6 && Math.Abs(m.Until ?? 0) < 1e6 && m.Fade is null or (> 0 and < 1e6) && (m.Tool == Tool.Text) == (m.Text is not null);

    private static Mark ToMark(Stroke s) => new(s.Style.Tool, s.Style.ColorRgb, s.Style.Size, s.Style.FadeAfter?.TotalSeconds, s.Style.Dashed, s.Style.Tip,
        [.. s.Points.SelectMany(p => new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1) })], [Math.Round(s.Tip.X, 1), Math.Round(s.Tip.Y, 1)],
        s.From.TotalSeconds, s.Until?.TotalSeconds, s.Text, s.Number);

    private static Stroke ToStroke(Mark m, long id) => new(id,
        new InkStyle(m.Tool, m.Color & 0xFFFFFF, m.Size, m.Fade is { } f ? TimeSpan.FromSeconds(f) : null, m.Dashed, m.Tip),
        m.Points.Chunk(2).Select(p => new InkPoint(p[0], p[1])), new InkPoint(m.End[0], m.End[1]),
        TimeSpan.FromSeconds(m.From), m.Until is { } u ? TimeSpan.FromSeconds(u) : null) { Text = m.Text, Number = m.Number };
}
