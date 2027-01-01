using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Tailspen.Core;

/// <summary>What one browser shares with Windows about the video or sound it plays.</summary>
/// <param name="App">The browser's program name, such as "chrome".</param>
/// <param name="Artist">The channel on YouTube. Empty for a file.</param>
/// <param name="Position">The time at the moment of reading, not at the browser's last update.</param>
public sealed record SharedMedia(string App, string Name, string Artist, TimeSpan Position, TimeSpan Length, double Speed, bool Playing, bool CanSeek)
{
    public bool IsSameAs(SharedMedia other) =>
        App == other.App && Name == other.Name && Artist == other.Artist && (Length - other.Length).Duration() <= LengthSlack;

    /// <summary>
    /// How close two lengths of one video are. A browser can correct YouTube's a little while it loads. A file's is always
    /// the same, and has to be: many recordings are called "1.mp4".
    /// </summary>
    internal TimeSpan LengthSlack => Artist.Length == 0 ? TimeSpan.FromSeconds(0.1) : ReplayFiles.LengthSlack;
}

/// <summary>A window of a browser. Its title starts with the name of the tab in front.</summary>
public readonly record struct BrowserWindow(string App, string Title);

/// <summary>
/// Decides from what the browsers share which video is open and what its time is. Plain data in, so it is
/// tested without Windows.
/// </summary>
public sealed class VideoClock
{
    /// <summary>Name and length change one after the other. Until they stay the same, they may belong to two videos.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(0.5);

    private static readonly TimeSpan NearEnd = TimeSpan.FromSeconds(1.5), LiveSlack = TimeSpan.FromSeconds(10), LiveUntil = TimeSpan.FromMinutes(1);

    private int _connection;       // 0 until the video has settled
    private SharedMedia? _video;   // as last read
    private SharedMedia? _first;   // as first read: its length is the one to compare with, or a stream could grow unseen in small steps
    private long _since, _read;
    private (string App, string Name)? _live;

    /// <summary>The video that is followed, also while it has ended.</summary>
    public SharedMedia? Video => _connection == 0 ? null : _video;

    /// <param name="media">What is shared now.</param>
    /// <param name="windows">The browser windows, from front to back.</param>
    /// <param name="now">From <see cref="Stopwatch.GetTimestamp"/>.</param>
    public ReplayState Update(IReadOnlyList<SharedMedia> media, IReadOnlyList<BrowserWindow> windows, long now)
    {
        // Only what a tab in front shows. Anything else is music, or a video nobody is looking at.
        SharedMedia? open = windows.Select(w => media.FirstOrDefault(m => m.App == w.App && IsTitleOf(w.Title, m.Name))).FirstOrDefault(m => m is not null);
        if (open is null)
        {
            // Another tab is in front for a moment. The video is hidden, but still the same.
            if (Video is { } known && media.FirstOrDefault(_first!.IsSameAs) is { } hidden)
            {
                _video = hidden;
                _read = now;
                return State(hidden, now);
            }
            if (Video is { } v && windows.Any(w => w.App == v.App && IsTitleOf(w.Title, v.Name)))
            {
                // A browser stops sharing a video that has ended. Its drawings should stay within reach.
                if (v.Position + Stopwatch.GetElapsedTime(_read, now) * (v.Playing ? v.Speed : 0) >= v.Length - NearEnd)
                    return State(v with { Position = v.Length, Playing = false }, now) with { Ended = true };
                if (Stopwatch.GetElapsedTime(_read, now) < SettleTime) return State(v with { Playing = false }, now);
            }
            return Nothing(media.Count > 0 ? "No video in front" : "No video found. It has to play in Chrome or Edge, with sound");
        }

        if (_first is null || !open.IsSameAs(_first))
        {
            // A live stream grows as fast as time passes. Every length would look like another video. After an
            // advertisement the length changes too, but not by the time that passed.
            if (_first is { } first && first.App == open.App && first.Name == open.Name && open.Length > first.Length && open.Position > _video!.Position &&
                (open.Length - first.Length - Stopwatch.GetElapsedTime(_since, now)).Duration() < LiveSlack)
                _live = (open.App, open.Name);
            _connection = 0;
            _since = now;
            _first = open;
        }
        _video = open;
        _read = now;
        // It stopped growing. At its end that is no proof, because some streams grow in large steps.
        if (_live is not null && Stopwatch.GetElapsedTime(_since, now) > LiveUntil && open.Position < open.Length - LiveUntil) _live = null;
        if (_live == (open.App, open.Name) || !open.CanSeek || open.Name.Length == 0 || open.Length <= TimeSpan.Zero) return Nothing("This video cannot be followed. Live streams have no fixed time", keep: true);
        _live = null;
        if (_connection == 0 && Stopwatch.GetElapsedTime(_since, now) >= SettleTime) _connection = ReplayState.NewConnection();
        return _connection == 0 ? Nothing("Recognizing the video", keep: true) : State(open, now);
    }

    private ReplayState State(SharedMedia v, long now)
    {
        TimeSpan time = v.Position < TimeSpan.Zero ? TimeSpan.Zero : v.Position > v.Length ? v.Length : v.Position;
        // While a browser waits for data, it can call that playing at speed 0.
        return new(_connection, new Playback(time, v.Length, v.Speed, !v.Playing || v.Speed == 0, false), now, null, Fingerprint(v), false, "Connected") { LengthSlack = v.LengthSlack };
    }

    private ReplayState Nothing(string status, bool keep = false)
    {
        _connection = 0;
        if (!keep) _video = _first = null;
        return ReplayState.None(status);
    }

    /// <summary>Only this code is kept, not what the user watches.</summary>
    private static string Fingerprint(SharedMedia v) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(v.Name + "\n" + v.Artist)))[..24].ToLowerInvariant();

    /// <summary>
    /// True if a browser window shows the tab with this name. YouTube puts the number of messages in front, such as "(3) ".
    /// </summary>
    public static bool IsTitleOf(string title, string name)
    {
        string t = Plain(title), n = Plain(name);
        return n.Length > 0 && (Starts(t) || t.StartsWith('(') && t.IndexOf(") ", StringComparison.Ordinal) is > 1 and < 8 and var end && t[1..end].All(c => char.IsAsciiDigit(c) || c == '+') && Starts(t[(end + 2)..]));

        bool Starts(string text) => text.StartsWith(n, StringComparison.Ordinal) && (text.Length == n.Length || text[n.Length] == ' ');
    }

    /// <summary>Without invisible characters and double spaces, which differ between a title and a name.</summary>
    private static string Plain(string text) =>
        string.Join(' ', new string([.. text.Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
