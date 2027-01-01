namespace Tailspen.Core.Recording;

/// <summary>
/// One stereo track out of several sources. Every packet goes where its time says, so a source that starts late,
/// stops or has gaps never moves the sound that follows. Used from several threads.
/// </summary>
/// <remarks>
/// A sound device has a clock of its own, which runs a little faster or slower than the computer's. Packets of one
/// source are joined without a seam, and one frame is left out or doubled now and then to stay in place. Nobody hears that.
/// </remarks>
public sealed class SoundMixer(int rate, int sources)
{
    public const int Channels = 2;

    private readonly Lock _gate = new();
    private readonly float[] _ring = new float[rate * 4 * Channels]; // 4 seconds
    private readonly long?[] _next = new long?[sources];             // where each source goes on, in frames
    private long _taken;

    private int Room => _ring.Length / Channels;

    /// <summary>A difference this small is left alone, because times of packets are never quite even.</summary>
    private readonly int _close = rate / 200;

    /// <summary>A difference this large is a gap in the sound, not a clock that is slightly off.</summary>
    private readonly int _far = rate / 10;

    /// <param name="stereo">Left and right in turns.</param>
    /// <param name="at">When the first of them was heard.</param>
    public void Add(int source, ReadOnlySpan<float> stereo, TimeSpan at)
    {
        int frames = stereo.Length / Channels;
        if (frames == 0) return;
        lock (_gate)
        {
            long wanted = (long)Math.Round(at.TotalSeconds * rate);
            long start = _next[source] ?? wanted;
            long off = wanted - start;
            if (Math.Abs(off) > _far) start = wanted;
            else if (off > _close) Put(start++, stereo[..Channels]); // late: the first frame twice
            else if (off < -_close) // early: without the first frame
            {
                stereo = stereo[Channels..];
                frames--;
            }
            for (int i = 0; i < frames; i++) Put(start + i, stereo.Slice(i * Channels, Channels));
            _next[source] = start + frames;
        }
    }

    private void Put(long frame, ReadOnlySpan<float> sound)
    {
        if (frame < _taken || frame >= _taken + Room) return; // too late to be heard, or a time that cannot be right
        int place = (int)(frame % Room) * Channels;
        _ring[place] += sound[0];
        _ring[place + 1] += sound[1];
    }

    /// <summary>Everything from the last call up to this time, with silence where there was no sound.</summary>
    /// <param name="at">Where it starts.</param>
    public short[] Take(TimeSpan until, out TimeSpan at)
    {
        lock (_gate)
        {
            at = TimeSpan.FromSeconds((double)_taken / rate);
            long end = (long)(until.TotalSeconds * rate);
            if (end <= _taken) return [];
            var sound = new short[(end - _taken) * Channels];
            for (int i = 0; i < sound.Length; i++)
            {
                long frame = _taken + i / Channels;
                if (frame >= _taken + Room) break; // after a long stall the rest is silence
                int place = (int)(frame % Room) * Channels + i % Channels;
                sound[i] = (short)(Limit(_ring[place]) * short.MaxValue);
                _ring[place] = 0;
            }
            _taken = end;
            return sound;
        }
    }

    /// <summary>Leaves ordinary sound alone and rounds off what would be too loud, instead of letting it crackle.</summary>
    private static float Limit(float v)
    {
        const float knee = 0.8f;
        float size = Math.Abs(v);
        return size <= knee || !float.IsFinite(v) ? (float.IsFinite(v) ? v : 0) : MathF.CopySign(knee + (1 - knee) * MathF.Tanh((size - knee) / (1 - knee)), v);
    }
}
