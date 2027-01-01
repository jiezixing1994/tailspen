namespace Tailspen.Core;

/// <summary>Something that plays and tells its time: a League replay or a video.</summary>
public interface IClock : IDisposable
{
    ReplayState State { get; }

    /// <summary>Paused, or about to be because of an order that is still under way.</summary>
    bool IsPaused { get; }

    void Pause();
    void Play();

    /// <summary>Goes to a time and pauses there.</summary>
    void Show(TimeSpan time);

    /// <summary>Waits until everything asked for has been sent, for quitting.</summary>
    void Flush(TimeSpan limit);
}
