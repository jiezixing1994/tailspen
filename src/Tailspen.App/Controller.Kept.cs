using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>Keeps the last frozen drawing and the boards for the next start. The files are <see cref="KeptDrawings"/>.</summary>
internal sealed partial class Controller
{
    private readonly DispatcherTimer _keep = new() { Interval = TimeSpan.FromSeconds(0.5) };
    private KeptDrawings? _kept; // null if nothing is kept, as in a self-check from the command line
    private KeptState _keptState = new(null, 0, 0, 0);
    private IReadOnlyList<KeptScreen> _frozenKept = []; // the pictures in the frozen windows

    /// <summary>What was last given to <see cref="KeptDrawings"/>. It tries until it is saved.</summary>
    /// <param name="Frozen">Null if there is no frozen drawing to keep.</param>
    private sealed record KeptState(InkDocument? Frozen, int FrozenVersion, int White, int Black);

    /// <summary>Before the windows open. The pictures are only read when they are wanted.</summary>
    private void LoadKept(Settings settings)
    {
        _kept = new KeptDrawings(Path.Combine(Log.Folder, "kept"), Log.Write);
        _kept.Trouble += () => _dispatcher.BeginInvoke(() => Problem?.Invoke("Your last drawing cannot be saved right now, so it would be lost if tailspen closes. Is the disk full?"));
        if (!settings.KeepDrawings)
        {
            _kept.KeepFrozen([], [], []); // it may have been impossible to delete when this was switched off
            return;
        }
        KeptFrozen? frozen = _kept.LoadFrozen();
        Session.Restore(frozen?.Strokes ?? [], _kept.LoadBoard(BoardColor.White), _kept.LoadBoard(BoardColor.Black));
        if (frozen is null || Session.LastFrozen is not { } ink) return;
        _still = new(ink, frozen.Screens, null, ink.Version); // the recap had its chance before the restart
        _keptState = _keptState with { Frozen = ink };
    }

    /// <summary>The self-check draws too. Call the result afterwards to put the user's drawings back.</summary>
    /// <param name="folder">Where drawings are kept meanwhile.</param>
    public Action LendDrawings(string folder)
    {
        KeepNow(); // what the user did last still belongs in their own folder
        (Still? still, KeptDrawings? kept, KeptState state) = (_still, _kept, _keptState);
        Action giveBack = Session.Lend();
        var lent = _kept = new KeptDrawings(folder, Log.Write);
        _still = null;
        _keptState = new(null, 0, 0, 0);
        return () =>
        {
            _keep.Stop();
            lent.Flush(TimeSpan.FromSeconds(2));
            lent.Dispose();
            (_still, _kept, _keptState) = (still, kept, state);
            giveBack();
        };
    }

    private static Int32Rect ToRect(Area a) => new((int)a.X, (int)a.Y, (int)a.Width, (int)a.Height);

    private static List<KeptScreen> ToKeep(List<(Int32Rect Monitor, BitmapSource Picture)> screens) =>
        [.. screens.Select(s => new KeptScreen(new(s.Monitor.X, s.Monitor.Y, s.Monitor.Width, s.Monitor.Height), to => Pictures.Write(s.Picture, to)))];

    private Task<List<(Int32Rect Monitor, BitmapSource Picture)>> ReadPicturesAsync(IReadOnlyList<KeptScreen> screens)
    {
        string folder = _kept!.Folder;
        return Task.Run(() => ReadPictures(folder, screens));
    }

    private static List<(Int32Rect Monitor, BitmapSource Picture)> ReadPictures(string folder, IReadOnlyList<KeptScreen> screens) => [.. screens.Select(s =>
    {
        (Int32Rect monitor, BitmapSource picture) = (ToRect(s.Monitor), Pictures.Read(Path.Combine(folder, s.File!)));
        if (picture.PixelWidth != monitor.Width || picture.PixelHeight != monitor.Height) throw new InvalidDataException("A kept picture has the wrong size.");
        return (monitor, picture);
    })];

    /// <summary>The files are about to be deleted, but the drawing should still come back until tailspen closes.</summary>
    private void TakePictures()
    {
        try
        {
            List<(Int32Rect Monitor, BitmapSource Picture)> screens = ReadPictures(_kept!.Folder, _still!.Kept);
            _still = _still with { Kept = ToKeep(screens), Screens = screens };
        }
        catch (Exception e) { Log.Write("A kept picture could not be read: " + e); }
    }

    /// <summary>The frozen drawing to keep: the one on screen once it has marks, otherwise the last one that was left.</summary>
    private (InkDocument Ink, IReadOnlyList<KeptScreen> Screens)? FrozenToKeep()
    {
        if (!Settings.KeepDrawings) return null;
        if (_frozen.Count > 0 && Session.HasFrozenScreen && !Session.FrozenInk.IsReplay)
        {
            if (Session.FrozenInk.Strokes.Count > 0) return (Session.FrozenInk, _frozenKept);
            if (Session.IsRecalled) return null; // cleared
        }
        return _still is { Ink.Strokes.Count: > 0 } ? (_still.Ink, _still.Kept) : null;
    }

    private KeptState WantedState()
    {
        InkDocument? frozen = FrozenToKeep()?.Ink;
        return new(frozen, frozen?.Version ?? 0, Board(BoardColor.White), Board(BoardColor.Black));

        int Board(BoardColor color) => Settings.KeepDrawings ? Session.InkOn(color).Version : -1;
    }

    /// <summary>After every change. Saves at most twice a second.</summary>
    private void KeepSoon()
    {
        if (_kept is not null && !_keep.IsEnabled && WantedState() != _keptState) _keep.Start();
    }

    /// <summary>Gives what changed to the saving thread.</summary>
    private void KeepNow()
    {
        _keep.Stop();
        if (_kept is null) return;
        if (!Settings.KeepDrawings && _still is { Screens: null }) TakePictures();
        KeptState before = _keptState;
        _keptState = WantedState();
        if (_keptState.Frozen != before.Frozen || _keptState.FrozenVersion != before.FrozenVersion)
        {
            (InkDocument Ink, IReadOnlyList<KeptScreen> Screens)? now = FrozenToKeep();
            // Undo can bring these back, as long as they are in use.
            IReadOnlyList<KeptScreen> needed = Settings.KeepDrawings ? [.. _still?.Kept ?? [], .. _frozen.Count > 0 ? _frozenKept : []] : [];
            _kept.KeepFrozen(now is { } n ? [.. n.Ink.Strokes] : [], now?.Screens ?? [], needed);
        }
        if (_keptState.White != before.White) KeepBoard(BoardColor.White);
        if (_keptState.Black != before.Black) KeepBoard(BoardColor.Black);

        void KeepBoard(BoardColor color) => _kept.KeepBoard(color, Settings.KeepDrawings ? [.. Session.InkOn(color).Strokes] : []);
    }
}
