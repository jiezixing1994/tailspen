using System.IO;
using System.Runtime.InteropServices;
using Tailspen.Core.Recording;

namespace Tailspen.App.Recording;

/// <param name="Monitor">The name of the monitor to record, from <see cref="Screens.NameAt"/>.</param>
/// <param name="Microphone">Its id, or null to record no voice.</param>
internal sealed record LessonOptions(string Monitor, string? Microphone, bool ComputerSound, bool Small, string Folder);

/// <param name="Files">Usually one. More if the recording had to go on in another file.</param>
internal sealed record Lesson(IReadOnlyList<string> Files, TimeSpan Length, string? Problem);

/// <summary>
/// Records one lesson. A thread of its own writes 30 pictures a second and the sound that belongs to them, all placed
/// by the computer's clock. If the computer cannot keep up, pictures are left out and the sound stays where it was.
/// </summary>
/// <remarks>
/// If writing fails or the monitor changes its size, the file is finished and the recording goes on in a new one.
/// The microphone is open only while this records with the voice on: pausing and muting close it.
/// </remarks>
internal sealed class Recorder
{
    private const int Voice = 0, Computer = 1;

    /// <summary>Sound arrives a little after it was heard, so it is written this much later than the picture.</summary>
    private static readonly TimeSpan SoundDelay = TimeSpan.FromSeconds(0.25);
    private const long LeastSpace = 500_000_000;

    private readonly LessonOptions _options;
    private readonly List<string> _files = [];
    private readonly TaskCompletionSource<Lesson> _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Lock _sources = new(); // opening and closing of the sound devices
    private SoundSource? _voice, _computer;
    private bool _muted, _closed;

    private readonly Lock _gate = new();    // the two below, which change together
    private RecordingTime? _time;
    private SoundMixer _mixer = NewMixer();
    private bool _paused;

    private volatile bool _stop;
    private long _lastWrite, _bytes, _before; // ticks, bytes, ticks of the earlier files
    private string? _problem;

    public Recorder(LessonOptions options)
    {
        _options = options;
        _lastWrite = SoundSource.Now.Ticks;
        new Thread(Run) { IsBackground = true, Name = "Recorder", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>Done when the recording runs, or failed with a reason the user can read.</summary>
    public Task Started => _started.Task;
    public Task<Lesson> Finished => _finished.Task;

    public bool HasVoice => _options.Microphone is not null;
    public bool IsPaused { get { lock (_gate) return _paused; } }
    public bool IsMuted { get { lock (_sources) return _muted; } }
    public long Bytes => Interlocked.Read(ref _bytes);

    public TimeSpan Length
    {
        get { lock (_gate) return TimeSpan.FromTicks(Interlocked.Read(ref _before)) + (_time?.Length(SoundSource.Now) ?? TimeSpan.Zero); }
    }

    /// <summary>Nothing has been written for a while although it should have been.</summary>
    public bool IsStuck => !IsPaused && !_finished.Task.IsCompleted && SoundSource.Now.Ticks - Interlocked.Read(ref _lastWrite) > TimeSpan.TicksPerSecond * 3;

    /// <summary>Null while the microphone is closed.</summary>
    public SoundSource? VoiceSource { get { lock (_sources) return _voice; } }

    public void Pause()
    {
        lock (_gate)
        {
            _paused = true;
            _time?.Pause(SoundSource.Now);
        }
        Task.Run(UpdateSources);
    }

    public void Resume()
    {
        lock (_gate)
        {
            _paused = false;
            Interlocked.Exchange(ref _lastWrite, SoundSource.Now.Ticks);
            _time?.Resume(SoundSource.Now);
        }
        Task.Run(UpdateSources);
    }

    public void SetMuted(bool muted)
    {
        lock (_sources) _muted = muted;
        Task.Run(UpdateSources); // closing a device can take a moment
    }

    /// <summary>The last half second is still written. Wait for <see cref="Finished"/>.</summary>
    public void Stop()
    {
        lock (_gate) _time?.Pause(SoundSource.Now);
        _stop = true;
        // Not left to the recorder's thread, which an encoder can hold up.
        Task.Delay(SoundDelay).ContinueWith(_ => CloseSources(), TaskScheduler.Default);
    }

    // --- Sound

    private static SoundMixer NewMixer() => new(SoundSource.Rate, 2);

    private void UpdateSources()
    {
        lock (_sources)
        {
            bool paused = IsPaused; // asked in here, or an older answer could open the microphone again
            Set(ref _voice, _options.Microphone is not null && !_muted && !paused && !_closed, _options.Microphone, Voice);
            Set(ref _computer, _options.ComputerSound && !paused && !_closed, null, Computer);
        }

        void Set(ref SoundSource? source, bool wanted, string? device, int number)
        {
            if (wanted) source ??= new SoundSource(device, (sound, at) => Hear(number, sound, at));
            else
            {
                source?.Dispose();
                source = null;
            }
        }
    }

    /// <summary>For good.</summary>
    private void CloseSources()
    {
        lock (_sources) _closed = true;
        UpdateSources();
    }

    private void Hear(int source, ReadOnlySpan<float> sound, TimeSpan at)
    {
        lock (_gate)
            if (_time?.Find(at) is { } place) _mixer.Add(source, sound, place);
    }

    // --- The recorder's thread

    private void Run()
    {
        try
        {
            Directory.CreateDirectory(_options.Folder);
            if (!HasSpace()) throw new InvalidOperationException("The disk with your lessons folder is almost full.");
            UpdateSources();
            if (VoiceSource is { } voice && !Opens(voice.Opened, out string why) && !_stop) // stopping closes it too
                throw new InvalidOperationException(why);

            bool useCard = true;
            for (int failures = 0; !_stop && failures < 3;)
            {
                TimeSpan before = Length;
                try
                {
                    End end = RecordFile(useCard);
                    if (_stop) break;
                    _problem = end switch
                    {
                        End.NoSpace => "The disk is almost full, so the recording was ended and saved.",
                        End.Slept => "The computer stood still for a while, so the video goes on in another file.",
                        _ => "The screen changed its size, so the video goes on in another file.",
                    };
                    if (end == End.NoSpace) break;
                }
                catch (Exception e) when (!_started.Task.IsCompleted && failures == 2) { throw new InvalidOperationException("The screen could not be recorded. " + Explain(e), e); }
                catch (MonitorGoneException) when (_started.Task.IsCompleted) { _problem = "The recorded screen was disconnected, so the recording was ended and saved."; break; }
                catch (Exception e)
                {
                    Log.Write($"Recording failed{(useCard ? " with the graphics card" : "")}: {e}");
                    useCard = false; // Windows' own encoder is slower but works everywhere
                    failures = Length - before > TimeSpan.FromSeconds(10) ? 1 : failures + 1;
                    _problem = _stop ? "The very end may be missing. " + Explain(e) : failures == 3 ? "The recording ended early. " + Explain(e) : _files.Count > 0 ? "Recording was interrupted, so the video goes on in another file." : null;
                }
            }
        }
        catch (Exception e)
        {
            if (!_started.TrySetException(e)) _problem = e.Message;
            else Log.Write("Could not start recording: " + e);
        }
        finally
        {
            CloseSources();
            var lesson = new Lesson(_files, Length, _problem);
            _started.TrySetException(new InvalidOperationException("Stopped before it began."));
            _finished.SetResult(lesson);
        }
    }

    private static bool Opens(Task opened, out string why)
    {
        why = "The microphone does not answer. Check that it is plugged in and not used by another program alone.";
        try
        {
            if (opened.Wait(TimeSpan.FromSeconds(4))) return true;
        }
        catch (AggregateException e)
        {
            const int accessDenied = unchecked((int)0x80070005);
            if (e.InnerException?.HResult == accessDenied) why = "Windows does not let programs use the microphone. Allow it in Windows Settings, under Privacy, Microphone, for desktop apps.";
        }
        return false;
    }

    private static string Explain(Exception e) => e switch
    {
        IOException or UnauthorizedAccessException => "Check the folder for lessons in Settings.",
        DllNotFoundException => "This Windows has no video encoder. Install the free Media Feature Pack in Windows Settings, under Optional features.",
        _ => e.Message,
    };

    private enum End { Stopped, ScreenChanged, Slept, NoSpace }

    /// <summary>Longer than any delay while writing. The computer was asleep, even if Windows did not say so before.</summary>
    private const int SleepPictures = 30 * VideoFormat.FramesPerSecond;

    private sealed class MonitorGoneException() : Exception("The recorded screen is gone.");

    private bool HasSpace()
    {
        long free;
        try { free = new DriveInfo(Path.GetFullPath(_options.Folder)).AvailableFreeSpace; }
        catch (ArgumentException) { return true; } // a folder on the network
        return free >= LeastSpace;
    }

    /// <summary>Writes one file until <see cref="Stop"/> or until the monitor changes. Whatever happens, the file is finished.</summary>
    private End RecordFile(bool useCard)
    {
        string path = LessonFiles.New(_options.Folder, DateTime.Now);
        long pictures = 0; // how long the file is, in pictures
        try
        {
            using var graphics = new Graphics();
            nint monitor = Screens.Handle(_options.Monitor);
            for (int i = 0; monitor == 0 && i < 20 && !_stop; i++) // Windows may not list it for a moment while it changes its size
            {
                Thread.Sleep(100);
                monitor = Screens.Handle(_options.Monitor);
            }
            if (monitor == 0) throw new MonitorGoneException(); // never record another one without being asked
            using var screen = new ScreenSource(graphics, monitor);
            int width = screen.Width & ~1, height = screen.Height & ~1;
            SpinWait.SpinUntil(() => screen.Pictures > 0, 1000); // or the video would start black
            using var file = new VideoFile(path, graphics, width, height, VideoFormat.For(width, height, _options.Small), useCard);
            lock (_gate)
            {
                _mixer = NewMixer();
                _time = new RecordingTime(SoundSource.Now);
                if (_paused || _stop) _time.Pause(SoundSource.Now);
            }
            End end = Write(screen, graphics, file, width, height, path, ref pictures);
            file.Finish();
            return end;
        }
        finally
        {
            lock (_gate)
            {
                Interlocked.Add(ref _before, pictures * TimeSpan.TicksPerSecond / VideoFormat.FramesPerSecond);
                _time = null;
            }
            if (File.Exists(path))
            {
                if (LessonFiles.Finish(path, out Mp4Finisher.Result? result, out string? problem) is { } video && pictures > 0) _files.Add(video);
                if (problem is not null)
                {
                    Log.Write($"{path} was not finished: {problem}");
                    _problem = "The video was kept, but could not be finished. Some players may not open it.";
                }
                if (result is { } r && Math.Abs(r.SoundOff.TotalSeconds) > 0.5) Log.Write($"Sound and picture differ in length by {r.SoundOff.TotalSeconds:F2} s.");
            }
        }
    }

    private End Write(ScreenSource screen, Graphics graphics, VideoFile file, int width, int height, string path, ref long next)
    {
        nint picture = 0;
        int shown = -1;
        long checkAt = 0;
        End end = End.Stopped;
        try
        {
            while (!_stop && !screen.HasEnded)
            {
                TimeSpan length;
                lock (_gate) length = _time!.Length(SoundSource.Now);
                long slot = length.Ticks * VideoFormat.FramesPerSecond / TimeSpan.TicksPerSecond;
                if (slot < next)
                {
                    Thread.Sleep(IsPaused ? 20 : 2);
                    continue;
                }
                if (slot - next > SleepPictures)
                {
                    end = End.Slept;
                    break;
                }
                if (shown != screen.Pictures || picture == 0)
                {
                    shown = screen.Pictures;
                    Com.Release(ref picture);
                    picture = graphics.CreatePicture(width, height); // the encoder may still be reading the one before
                    screen.CopyTo(picture, width, height);
                }
                file.WritePicture(picture, slot);
                next = slot + 1;
                WriteSound(file, length - SoundDelay);
                Interlocked.Exchange(ref _lastWrite, SoundSource.Now.Ticks);
                _started.TrySetResult();

                if (slot < checkAt) continue;
                checkAt = slot + VideoFormat.FramesPerSecond * 2;
                if (!HasSpace())
                {
                    end = End.NoSpace;
                    break;
                }
                Interlocked.Exchange(ref _bytes, _files.Concat([path]).Sum(SizeOf));
            }
            if (!_stop && screen.HasEnded) end = End.ScreenChanged;
            TimeSpan last = TimeSpan.FromSeconds((double)next / VideoFormat.FramesPerSecond);
            Thread.Sleep(SoundDelay); // for the last words
            if (_stop) CloseSources();
            WriteSound(file, last);
            return end;
        }
        finally { Com.Release(ref picture); }
    }

    private void WriteSound(VideoFile file, TimeSpan until)
    {
        short[] sound;
        TimeSpan at;
        lock (_gate) sound = _mixer.Take(until, out at);
        if (sound.Length > 0) file.WriteSound(sound, at);
    }

    private static long SizeOf(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return 0; }
    }
}
