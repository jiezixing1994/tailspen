namespace Tailspen.Core;

/// <summary>
/// The drawings of the replay that is open: recognizes the replay, loads what was drawn before and saves changes.
/// Nothing is saved before the older file is loaded, or a new mark could replace it.
/// </summary>
public sealed class ReplayDrawings(ReplayFiles files, TimeSpan opened)
{
    /// <summary>League may not say who played. After this long the replay is recognized by its length alone.</summary>
    public static readonly TimeSpan WaitForPlayers = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(1), TryAgainAfter = TimeSpan.FromSeconds(1), GiveUpAfter = TimeSpan.FromSeconds(5);

    private string? _file; // null until the replay is recognized and its file is loaded
    private bool _byLengthAlone; // League has not said who played, so this may not be the replay's own file
    private string? _replaced;   // the file used until League did
    private bool _newer;
    private int _savedVersion;
    private TimeSpan? _saveAt;
    private TimeSpan _loadAt;
    private TimeSpan? _closing;

    public InkDocument Ink { get; } = new(fades: false, replay: true);
    public TimeSpan Length { get; set; }
    public TimeSpan LengthSlack { get; set; } = ReplayFiles.LengthSlack;

    /// <summary>Where League's window is, kept with the drawings.</summary>
    public Area? Window { get; set; }

    /// <summary>Where League's window was when the loaded drawings were last saved.</summary>
    public Area? SavedWindow { get; private set; }

    public bool IsLoaded => _file is not null;

    /// <summary>The file is from a newer tailspen, so it is left alone and nothing is saved.</summary>
    public bool CannotBeSaved { get; private set; }

    public bool HasUnsaved => Ink.Version != _savedVersion || _replaced is not null;

    /// <summary>What went wrong last, for the log. Empty once things work.</summary>
    public string Trouble { get; private set; } = "";

    /// <summary>Call regularly while the replay is open.</summary>
    /// <returns>True once: when the replay was recognized and its drawings are loaded.</returns>
    public bool Update(string? fingerprint, TimeSpan now)
    {
        _closing = null;
        if (!IsLoaded)
        {
            bool recognized = fingerprint is not null || now - opened >= WaitForPlayers;
            return recognized && now >= _loadAt && Load(fingerprint, now);
        }
        if (_byLengthAlone && fingerprint is not null && now >= _loadAt) MoveToOwnFile(fingerprint, now);
        if (HasUnsaved) _saveAt ??= now + SaveAfter;
        if (now >= _saveAt) Save(now);
        return false;
    }

    /// <summary>Saves the rest when the replay was closed. Call again while it returns false.</summary>
    public bool Finish(string? fingerprint, TimeSpan now)
    {
        _closing ??= now;
        if (HasUnsaved && !IsLoaded && !CannotBeSaved) Load(fingerprint, now);
        if (HasUnsaved && IsLoaded) Save(now);
        return !HasUnsaved || CannotBeSaved || now - _closing >= GiveUpAfter;
    }

    private bool Load(string? fingerprint, TimeSpan now)
    {
        if (CannotBeSaved) return false;
        try
        {
            string file = files.PathFor(fingerprint, Length, LengthSlack);
            if (file == _file) return true;
            SavedReplay saved = ReplayFiles.Load(file, Ink.All.Select(s => s.Id).Append(0).Min());
            Ink.Load(saved.Strokes.Where(s => !Ink.All.Any(s.IsCopyOf))); // a move that was cut short leaves copies
            SavedWindow = saved.Window;
            _file = file;
            _byLengthAlone = fingerprint is null;
            Trouble = "";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A virus scanner or backup can hold the file for a moment. Only a newer file stays closed to us.
            _newer = e is NewerFileException;
            CannotBeSaved = _newer && !IsLoaded;
            Trouble = e.Message;
            _loadAt = now + TryAgainAfter;
            return false;
        }
    }

    /// <summary>League said who played after all. If the replay has a file of its own, its drawings join these there.</summary>
    private void MoveToOwnFile(string fingerprint, TimeSpan now)
    {
        string before = _file!;
        // A newer file cannot be joined, so then these drawings stay where they are.
        if (!Load(fingerprint, now) && !_newer) return;
        if (_file != before) _replaced = before;
        _byLengthAlone = false;
    }

    private void Save(TimeSpan now)
    {
        try
        {
            ReplayFiles.Save(_file!, Ink.All, Length, Window ?? SavedWindow);
            if (_replaced is not null) ReplayFiles.SetAside(_replaced);
            _replaced = null;
            _savedVersion = Ink.Version;
            _saveAt = null;
            Trouble = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trouble = e.Message;
            _saveAt = now + TryAgainAfter;
        }
    }
}
