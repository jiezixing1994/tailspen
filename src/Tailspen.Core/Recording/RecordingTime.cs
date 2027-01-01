namespace Tailspen.Core.Recording;

/// <summary>
/// Turns the computer's clock into time in the video, which leaves out the pauses. Can be asked from any thread,
/// also about a moment that has passed.
/// </summary>
public sealed class RecordingTime(TimeSpan start)
{
    private readonly record struct Stretch(TimeSpan From, TimeSpan? To, TimeSpan InVideo);

    private readonly Lock _gate = new();
    private readonly List<Stretch> _stretches = [new(start, null, TimeSpan.Zero)];

    public bool IsPaused { get { lock (_gate) return _stretches[^1].To is not null; } }

    public void Pause(TimeSpan now)
    {
        lock (_gate)
            if (_stretches[^1] is { To: null } last) _stretches[^1] = last with { To = now };
    }

    public void Resume(TimeSpan now)
    {
        lock (_gate)
            if (_stretches[^1] is { To: { } end } last) _stretches.Add(new(now, null, last.InVideo + (end - last.From)));
    }

    /// <summary>How long the video is at this moment. It stands still during a pause.</summary>
    public TimeSpan Length(TimeSpan now)
    {
        lock (_gate)
        {
            Stretch last = _stretches[^1];
            return last.InVideo + ((last.To ?? now) - last.From);
        }
    }

    /// <summary>Where a moment is in the video, or null if it is in none of it.</summary>
    public TimeSpan? Find(TimeSpan moment)
    {
        lock (_gate)
        {
            for (int i = _stretches.Count - 1; i >= 0; i--)
            {
                Stretch s = _stretches[i];
                if (moment >= s.From) return s.To is { } end && moment >= end ? null : s.InVideo + (moment - s.From);
            }
            return null;
        }
    }
}
