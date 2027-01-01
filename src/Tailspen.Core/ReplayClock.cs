namespace Tailspen.Core;

/// <summary>What League says about the replay. Times are replay time.</summary>
public readonly record struct Playback(TimeSpan Time, TimeSpan Length, double Speed, bool Paused, bool Seeking)
{
    public bool IsRunning => !Paused && !Seeking;

    /// <summary>League answers a few times a second. In between, the time moves on by itself, but not for long: League may have stalled.</summary>
    public static readonly TimeSpan LongestGuess = TimeSpan.FromSeconds(0.5);

    /// <param name="age">How long ago this answer arrived.</param>
    public TimeSpan TimeAfter(TimeSpan age)
    {
        if (!IsRunning) return Time;
        TimeSpan time = Time + (age < LongestGuess ? age : LongestGuess) * Speed;
        return time > Length ? Length : time;
    }
}

/// <summary>Finds the next and previous drawing.</summary>
public static class Moments
{
    /// <summary>Marks started within this time are one drawing. Below the shortest fade time, so all of them show together.</summary>
    public static readonly TimeSpan OneDrawing = TimeSpan.FromSeconds(0.9);

    /// <summary>The time to go to for each drawing: when its last mark was started, so none is missing.</summary>
    public static IReadOnlyList<TimeSpan> Of(IEnumerable<Stroke> strokes)
    {
        var moments = new List<TimeSpan>();
        TimeSpan first = TimeSpan.MinValue;
        foreach (TimeSpan from in strokes.Select(s => s.From).Order())
        {
            if (moments.Count > 0 && from - first < OneDrawing) moments[^1] = from;
            else
            {
                moments.Add(from);
                first = from;
            }
        }
        return moments;
    }

    /// <param name="direction">1 for the next one, -1 for the previous one.</param>
    /// <returns>Its place in the list, or -1.</returns>
    public static int Find(IReadOnlyList<TimeSpan> moments, TimeSpan now, int direction)
    {
        TimeSpan slack = TimeSpan.FromMilliseconds(50);
        for (int i = direction > 0 ? 0 : moments.Count - 1; i >= 0 && i < moments.Count; i += direction)
            if (direction > 0 ? moments[i] > now + slack : moments[i] < now - slack) return i;
        return -1;
    }
}
