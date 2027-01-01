using System.Globalization;
using System.Text.Json;

namespace Tailspen.Core;

/// <summary>The saved drawings of one replay.</summary>
/// <param name="Window">Where League's window was. Marks are in screen pixels, so they only fit there.</param>
public sealed record SavedReplay(IReadOnlyList<Stroke> Strokes, Area? Window);

/// <summary>The file was written by a newer tailspen. Do not save over it.</summary>
public sealed class NewerFileException() : IOException("These drawings were saved by a newer tailspen.");

/// <summary>Keeps the drawings of each replay in a file of its own.</summary>
public sealed class ReplayFiles(string folder)
{
    private const int CurrentFormat = 2; // 2 added zones on the ground. Files without one stay 1, so an older tailspen can use them.
    private const string Unknown = "unknown"; // in place of who played

    /// <summary>Two lengths this close are the same replay.</summary>
    public static readonly TimeSpan LengthSlack = TimeSpan.FromSeconds(2);

    /// <summary>Without knowing the players, only this close counts.</summary>
    private static readonly TimeSpan LengthAlone = TimeSpan.FromSeconds(0.1);

    private static readonly JsonSerializerOptions Options = SavedMark.Options;

    private sealed record Header(int Format);
    private sealed record Content(int Format, double Length, Area? Window, List<SavedMark> Marks);

    public string Folder => folder;

    /// <summary>
    /// The file for a replay: the one it already has, or a new name. A file name is who played, then the length in
    /// seconds: "4f0c...-1873.4.json", or "unknown-1873.4.json" if League did not say who played.
    /// </summary>
    /// <param name="fingerprint">From <see cref="ReplayState.Fingerprint"/>, or null if it is not known.</param>
    public string PathFor(string? fingerprint, TimeSpan length, TimeSpan? slack = null)
    {
        string[] paths = Directory.Exists(folder) ? Directory.GetFiles(folder, "*-*.json") : [];
        var near = paths.Select(path => (Path: path, Parts: Path.GetFileNameWithoutExtension(path).Split('-', 2)))
            .Select(f => (f.Path, Who: f.Parts[0], Away: double.TryParse(f.Parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? Math.Abs(s - length.TotalSeconds) : double.NaN))
            .Where(f => f.Who == fingerprint ? f.Away <= (slack ?? LengthSlack).TotalSeconds : (fingerprint is null || f.Who == Unknown) && f.Away <= LengthAlone.TotalSeconds)
            .OrderBy(f => f.Who == fingerprint ? 0 : 1).ThenBy(f => f.Away).FirstOrDefault();
        return near.Path ?? Path.Combine(folder, FormattableString.Invariant($"{fingerprint ?? Unknown}-{length.TotalSeconds:0.0}.json"));
    }

    /// <summary>
    /// Empty if there is no file yet. A damaged file is set aside and counts as empty.
    /// </summary>
    /// <param name="before">The marks get ids below this one, because they are older than what was drawn since.</param>
    /// <exception cref="IOException">The file is there but cannot be used now. Do not save over it.</exception>
    public static SavedReplay Load(string path, long before = 0)
    {
        if (!File.Exists(path)) return new([], null);
        string text;
        try { text = File.ReadAllText(path); }
        catch (UnauthorizedAccessException e) { throw new IOException(e.Message, e); }

        Content? content;
        try
        {
            // The number first: the rest of a newer file may not fit, and that does not make it damaged.
            if (JsonSerializer.Deserialize<Header>(text, Options)?.Format > CurrentFormat) throw new NewerFileException();
            content = JsonSerializer.Deserialize<Content>(text, Options);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { content = null; }
        if (content?.Marks is not { } marks || marks.Any(m => !SavedMark.IsGood(m)))
        {
            try { File.Move(path, Path.ChangeExtension(path, ".broken"), overwrite: true); }
            catch (UnauthorizedAccessException e) { throw new IOException(e.Message, e); }
            return new([], null);
        }
        return new([.. marks.Select((m, i) => m.ToStroke(before - marks.Count + i))], content.Window);
    }

    /// <summary>Writes a new file and swaps it in, so a crash cannot leave half a file.</summary>
    public static void Save(string path, IReadOnlyList<Stroke> strokes, TimeSpan length, Area? window)
    {
        if (strokes.Count == 0 && !File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string fresh = path + ".new";
        File.WriteAllText(fresh, JsonSerializer.Serialize(new Content(strokes.Any(s => s.Ground is not null) ? CurrentFormat : 1, length.TotalSeconds, window, [.. strokes.Select(SavedMark.Write)]), Options));
        File.Move(fresh, path, overwrite: true);
    }

    /// <summary>
    /// Renames a file whose drawings are now in the replay's own file. Not deleted: another replay of the same
    /// length could have used it too. One that names other players stays.
    /// </summary>
    public static void SetAside(string path)
    {
        if (!Path.GetFileName(path).StartsWith(Unknown + "-", StringComparison.Ordinal)) return;
        try { File.Move(path, Path.ChangeExtension(path, ".moved"), overwrite: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the drawings are safe either way
    }
}
