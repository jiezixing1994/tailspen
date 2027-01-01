using System.Text.Json;

namespace Tailspen.Core;

/// <summary>The picture of one monitor of a frozen screen.</summary>
/// <param name="write">Writes it as a PNG, on any thread. Not needed if it came from a file.</param>
public sealed class KeptScreen(Area monitor, Action<Stream> write)
{
    public Area Monitor => monitor;

    /// <summary>Its file name, once it is saved. Set by the saving thread, which is also the only one to use it until then.</summary>
    public string? File { get; internal set; }

    internal void Write(Stream to) => write(to);
}

/// <summary>A frozen drawing as it was found at the start.</summary>
public sealed record KeptFrozen(IReadOnlyList<Stroke> Strokes, IReadOnlyList<KeptScreen> Screens);

/// <summary>
/// Keeps the last frozen drawing and the marks on the boards on disk, so they survive a crash, a restart and an
/// update. Saving happens on a thread of its own. Only the newest state of each drawing waits for its turn, and it
/// is tried again until it is saved.
/// </summary>
public sealed class KeptDrawings : IDisposable
{
    private const int Format = 1;
    private const string Frozen = "frozen";
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    private sealed record Header(int Format);
    private sealed record Screen(Area Monitor, string File);
    private sealed record Content(int Format, List<Screen>? Screens, List<SavedMark> Marks);

    /// <param name="Strokes">Empty: nothing is kept any more.</param>
    /// <param name="Needed">Other pictures that may still be wanted, so their files stay.</param>
    private sealed record Job(IReadOnlyList<Stroke> Strokes, IReadOnlyList<KeptScreen> Screens, IReadOnlyList<KeptScreen> Needed);

    private readonly string _folder;
    private readonly Action<string> _log;
    private readonly object _lock = new();
    private readonly Dictionary<string, Job> _waiting = [];
    private readonly HashSet<string> _unread = []; // there, but could not be read
    private readonly Dictionary<string, int> _failures = []; // in a row
    private readonly Dictionary<string, long> _tried = []; // when, as a count
    private string? _picturesTo; // where pictures that could not be moved yet belong
    private long _tries;
    private bool _working, _hurry, _closed;

    /// <param name="log">Called on any thread.</param>
    public KeptDrawings(string folder, Action<string> log)
    {
        _folder = folder;
        _log = log;
        // Below normal: saving must never take time from drawing.
        new Thread(Work) { IsBackground = true, Name = "Kept drawings", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public string Folder => _folder;

    /// <summary>Saving has failed several times in a row. Called once, on the saving thread. It is still being tried.</summary>
    public event Action? Trouble;

    // --- Reading, before anything is saved

    /// <returns>Null if there is none, or it cannot be read.</returns>
    public KeptFrozen? LoadFrozen()
    {
        Content? content = Load(Frozen);
        if (content is not { Screens.Count: > 0, Marks.Count: > 0 }) return null;
        return new(Strokes(content), [.. content.Screens.Select(s => new KeptScreen(s.Monitor, _ => throw new InvalidOperationException()) { File = s.File })]);
    }

    public IReadOnlyList<Stroke> LoadBoard(BoardColor color) => Load(NameOf(color)) is { } content ? Strokes(content) : [];

    /// <summary>Negative ids, so that what is drawn from now on lies above.</summary>
    private static List<Stroke> Strokes(Content content) => [.. content.Marks.Select((m, i) => m.ToStroke(i - content.Marks.Count))];

    private Content? Load(string name)
    {
        string path = PathOf(name);
        try
        {
            if (!File.Exists(path)) return null;
            string place = "broken";
            string text = ReadPatiently(path);
            try
            {
                // The number first: the rest of a newer file may not fit, and that does not make it damaged.
                if (JsonSerializer.Deserialize<Header>(text, SavedMark.Options)?.Format > Format) place = "newer";
                else if (JsonSerializer.Deserialize<Content>(text, SavedMark.Options) is { Marks: { } marks } content && marks.All(SavedMark.IsGood) &&
                    (content.Screens ?? []).All(s => s is { Monitor: { Width: > 0, Height: > 0 }, File: { } file } && file == Path.GetFileName(file))) return content;
            }
            catch (Exception e) when (e is JsonException or NotSupportedException) { }
            SetAside(name, place);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"A kept drawing could not be read ({name}): {e.Message}");
            lock (_lock) _unread.Add(name);
        }
        return null;
    }

    /// <summary>A virus scanner or backup can hold the file for a moment.</summary>
    private static string ReadPatiently(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception e) when (attempt < 5 && (e is IOException or UnauthorizedAccessException)) { Thread.Sleep(100); }
        }
    }

    /// <summary>
    /// Nothing is thrown away because this version cannot use it: it moves to a new folder, with its pictures. The
    /// drawing itself goes first, because that is the file another program may be holding.
    /// </summary>
    private void SetAside(string name, string place)
    {
        string folder = Path.Combine(_folder, $"{place} {DateTime.Now:yyyy-MM-dd HHmmss}");
        Directory.CreateDirectory(folder);
        try { File.Move(PathOf(name), Path.Combine(folder, name + ".json")); }
        catch
        {
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); // it is tried again every second
            throw;
        }
        _log($"A kept drawing was set aside ({name}): {folder}");
        if (name != Frozen) return;
        _picturesTo = folder;
        MovePictures();
    }

    /// <summary>The pictures of a drawing that was set aside. Does nothing if they are all there.</summary>
    private void MovePictures()
    {
        if (_picturesTo is not { } folder) return;
        foreach (string picture in PicturesIn(_folder)) File.Move(picture, Path.Combine(folder, Path.GetFileName(picture)));
        _picturesTo = null;
    }

    private static string[] PicturesIn(string folder) => Directory.GetFiles(folder, Frozen + "-*.png");

    // --- Saving

    /// <summary>Saves the frozen drawing soon. Without strokes, none is kept any more.</summary>
    /// <param name="strokes">Finished marks. The list must not change afterwards.</param>
    /// <param name="needed">Pictures of other frozen screens that may be wanted again.</param>
    public void KeepFrozen(IReadOnlyList<Stroke> strokes, IReadOnlyList<KeptScreen> screens, IReadOnlyList<KeptScreen> needed) => Put(Frozen, new(strokes, screens, needed));

    public void KeepBoard(BoardColor color, IReadOnlyList<Stroke> strokes) => Put(NameOf(color), new(strokes, [], []));

    /// <summary>Waits until everything is saved.</summary>
    /// <returns>False if that did not happen in time.</returns>
    public bool Flush(TimeSpan limit)
    {
        long end = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        lock (_lock)
        {
            _hurry = true;
            Monitor.PulseAll(_lock);
            while (_waiting.Count > 0 || _working)
            {
                long left = end - Environment.TickCount64;
                if (left <= 0 || !Monitor.Wait(_lock, (int)left)) break;
            }
            _hurry = false;
            return _waiting.Count == 0 && !_working;
        }
    }

    /// <summary>Stops saving. Call <see cref="Flush"/> first.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _closed = true;
            Monitor.PulseAll(_lock);
        }
    }

    private static string NameOf(BoardColor color) => color == BoardColor.White ? "whiteboard" : "blackboard";
    private string PathOf(string name) => Path.Combine(_folder, name + ".json");

    private void Put(string name, Job job)
    {
        lock (_lock)
        {
            _waiting[name] = job;
            Monitor.PulseAll(_lock);
        }
    }

    private void Work()
    {
        while (true)
        {
            string name;
            Job job;
            lock (_lock)
            {
                while (_waiting.Count == 0 && !_closed) Monitor.Wait(_lock);
                // One that cannot be saved must not hold up the others, so it comes last.
                if (!_closed && _waiting.Keys.All(_failures.ContainsKey)) Monitor.Wait(_lock, _hurry ? TimeSpan.FromMilliseconds(100) : RetryAfter);
                if (_closed) return;
                (name, job) = _waiting.OrderBy(w => _failures.ContainsKey(w.Key)).ThenBy(w => _tried.GetValueOrDefault(w.Key)).First();
                _tried[name] = ++_tries;
                _waiting.Remove(name);
                _working = true;
            }
            bool saved = Try(name, job);
            bool tell = false;
            lock (_lock)
            {
                _working = false;
                if (saved) _failures.Remove(name);
                else
                {
                    _waiting.TryAdd(name, job); // unless a newer one came meanwhile
                    tell = (_failures[name] = _failures.GetValueOrDefault(name) + 1) == 5;
                }
                Monitor.PulseAll(_lock);
            }
            if (tell) Trouble?.Invoke();
        }
    }

    private bool Try(string name, Job job)
    {
        try
        {
            string path = PathOf(name);
            if (name == Frozen) MovePictures();
            if (_unread.Contains(name))
            {
                if (File.Exists(path)) SetAside(name, "unread");
                _unread.Remove(name);
            }
            if (job.Strokes.Count > 0) Save(path, job);
            else if (File.Exists(path)) File.Delete(path);
            if (name == Frozen) DeletePictures([.. job.Screens, .. job.Needed]);
            return true;
        }
        catch (Exception e) // every kind: a full disk reaches us from the PNG encoder as a COMException
        {
            if (!_failures.ContainsKey(name)) _log($"A drawing could not be kept yet ({name}): {e}");
            return false;
        }
    }

    /// <summary>
    /// Pictures first, each flushed to the disk, then the file that names them, swapped in. So a crash or a power cut
    /// at any point leaves the drawing before it or this one, never a part.
    /// </summary>
    private void Save(string path, Job job)
    {
        Directory.CreateDirectory(_folder);
        foreach (KeptScreen screen in job.Screens)
        {
            if (screen.File is { } there && File.Exists(Path.Combine(_folder, there))) continue;
            string file = $"{Frozen}-{Guid.NewGuid():N}.png";
            string picture = Path.Combine(_folder, file);
            try { Write(picture, screen.Write); }
            catch
            {
                File.Delete(picture); // a part of a picture must not fill the disk
                throw;
            }
            screen.File = file;
        }
        var content = new Content(Format, job.Screens.Count == 0 ? null : [.. job.Screens.Select(s => new Screen(s.Monitor, s.File!))], [.. job.Strokes.Select(SavedMark.Write)]);
        Write(path + ".new", to => JsonSerializer.Serialize(to, content, SavedMark.Options));
        File.Move(path + ".new", path, overwrite: true);
    }

    private static void Write(string path, Action<Stream> write)
    {
        using var file = new FileStream(path, FileMode.Create);
        write(file);
        file.Flush(flushToDisk: true);
    }

    /// <summary>A picture that cannot be deleted now goes the next time.</summary>
    private void DeletePictures(IReadOnlyList<KeptScreen> except)
    {
        if (!Directory.Exists(_folder)) return;
        HashSet<string?> keep = [.. except.Select(s => s.File)];
        foreach (string path in PicturesIn(_folder).Where(p => !keep.Contains(Path.GetFileName(p))))
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
