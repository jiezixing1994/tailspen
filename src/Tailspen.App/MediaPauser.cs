using Windows.Media.Control;
using Player = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Tailspen.App;

/// <summary>
/// Pauses the recording while the screen is frozen, through the same Windows feature as the media keys.
/// Players that do not take part in it, such as in-game replay viewers, are left alone.
/// </summary>
internal sealed class MediaPauser
{
    private Player? _paused;
    private Task _work = Task.CompletedTask;

    /// <summary>Pauses only if exactly one player is playing. With two, guessing could stop the wrong one.</summary>
    public void Pause() => Queue(async () =>
    {
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        Player[] playing = [.. manager.GetSessions().Where(p => p.GetPlaybackInfo().PlaybackStatus == Status.Playing)];
        if (playing.Length == 1 && playing[0].GetPlaybackInfo().Controls.IsPauseEnabled && await playing[0].TryPauseAsync())
        {
            _paused = playing[0];
            // The player says yes before it has really paused. Resuming too early would find it still playing.
            for (int i = 0; i < 20 && _paused.GetPlaybackInfo().PlaybackStatus == Status.Playing; i++) await Task.Delay(50);
        }
    });

    /// <summary>Resumes only what <see cref="Pause"/> paused, and only if it is still paused.</summary>
    public void Resume() => Queue(async () =>
    {
        Player? player = _paused;
        _paused = null;
        if (player?.GetPlaybackInfo().PlaybackStatus == Status.Paused) await player.TryPlayAsync();
    });

    /// <summary>Leaves the video paused.</summary>
    public void Forget() => Queue(() =>
    {
        _paused = null;
        return Task.CompletedTask;
    });

    /// <summary>One at a time and in order, so a quick freeze and unfreeze cannot leave the video paused.</summary>
    private void Queue(Func<Task> step)
    {
        _work = Run(_work);

        async Task Run(Task previous)
        {
            await previous;
            try { await step(); }
            catch (Exception e) { Log.Write("Media control failed: " + e); } // freezing must work regardless
        }
    }
}
