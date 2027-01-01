using Tailspen.Core.Recording;
using Xunit;

namespace Tailspen.Core.Tests.Recording;

public class RecordingTimeTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Pauses_are_left_out()
    {
        var time = new RecordingTime(S(100));
        time.Pause(S(110));
        time.Pause(S(112)); // a second time changes nothing
        Assert.True(time.IsPaused);
        Assert.Equal(S(10), time.Length(S(115)));
        time.Resume(S(120));
        time.Resume(S(121));
        Assert.Equal(S(13), time.Length(S(123)));
        Assert.Equal(S(5), time.Find(S(105)));
        Assert.Null(time.Find(S(99)));
        Assert.Null(time.Find(S(115)));
        Assert.Equal(S(10.5), time.Find(S(120.5)));
    }
}

public class SoundMixerTests
{
    private const int Rate = 48000;
    private static TimeSpan Frames(long f) => TimeSpan.FromSeconds((double)f / Rate);
    private static float[] Stereo(int frames, Func<int, float> sound) => [.. Enumerable.Range(0, frames * 2).Select(i => sound(i / 2))];

    [Fact]
    public void Sound_lies_where_it_was_heard_and_the_rest_is_silent()
    {
        var mixer = new SoundMixer(Rate, 2);
        mixer.Add(0, Stereo(480, _ => 0.25f), Frames(4800));
        mixer.Add(1, Stereo(480, _ => 0.25f), Frames(5040));
        short[] sound = mixer.Take(Frames(9600), out TimeSpan at);
        Assert.Equal(TimeSpan.Zero, at);
        Assert.Equal(9600 * 2, sound.Length);
        Assert.Equal(0, sound[4799 * 2]);
        Assert.Equal(8191, sound[4800 * 2]);
        Assert.Equal(16383, sound[5100 * 2 + 1]); // both
        Assert.Equal(0, sound[5520 * 2]);
        mixer.Take(Frames(9700), out at);
        Assert.Equal(Frames(9600), at);
    }

    [Fact]
    public void Uneven_times_do_not_tear_the_sound()
    {
        var mixer = new SoundMixer(Rate, 1);
        var random = new Random(1);
        for (int i = 0; i < 100; i++)
            mixer.Add(0, Stereo(480, _ => 0.5f), Frames(480 * i + (i == 0 ? 0 : random.Next(-200, 200))));
        Assert.All(mixer.Take(Frames(47000), out _), v => Assert.Equal(16383, v));
    }

    [Theory]
    [InlineData(1.001)]
    [InlineData(0.999)]
    public void A_device_with_a_wrong_clock_stays_in_place(double speed)
    {
        // A short tone every second, from a device whose seconds are too long or short. Ten minutes at ten times the error of a bad one.
        var mixer = new SoundMixer(Rate, 1);
        double worst = 0;
        int found = 0;
        long taken = 0;
        for (int packet = 0; packet < 60_000; packet++)
        {
            long first = packet * 480L;
            mixer.Add(0, Stereo(480, i => (long)((first + i) * speed) % Rate < 480 ? 0.5f : 0.01f), Frames((long)(first * speed)));
            if (packet % 100 != 99) continue;
            short[] sound = mixer.Take(Frames((long)(first * speed) - Rate / 4), out _);
            for (int f = 1; f < sound.Length / 2; f++)
                if (sound[f * 2] > 9000 && sound[f * 2 - 2] < 9000)
                {
                    long off = (taken + f) % Rate;
                    worst = Math.Max(worst, Math.Min(off, Rate - off) / (double)Rate);
                    found++;
                }
            taken += sound.Length / 2;
        }
        Assert.InRange(found, 595, 601);
        Assert.InRange(worst, 0, 0.02); // seconds
    }

    [Fact]
    public void Late_wrong_and_loud_sound_does_no_harm()
    {
        var mixer = new SoundMixer(Rate, 2);
        mixer.Take(Frames(48000), out _);
        mixer.Add(0, Stereo(480, _ => 1), Frames(100));                // too late
        mixer.Add(0, Stereo(480, _ => 1), TimeSpan.FromHours(3));      // a time that cannot be
        mixer.Add(1, Stereo(480, _ => float.NaN), Frames(48000));
        mixer.Add(0, Stereo(480, _ => 3), Frames(49000));
        short[] sound = mixer.Take(Frames(60000), out _);
        Assert.Equal(0, sound[0]);
        Assert.InRange(sound[1100 * 2], 30000, short.MaxValue);
        Assert.Equal(48000 * 10 * 2, mixer.Take(Frames(540000), out _).Length); // longer than it holds
    }
}

public class VideoFormatTests
{
    [Theory]
    [InlineData(1920, 1080, false, 1920, 1080)]
    [InlineData(1920, 1080, true, 1280, 720)]
    [InlineData(3840, 2160, false, 2560, 1440)]
    [InlineData(3440, 1440, false, 2560, 1072)]
    [InlineData(1080, 1920, true, 720, 1280)]
    [InlineData(1023, 767, false, 1024, 768)]
    public void Fits_without_changing_the_shape(int w, int h, bool small, int width, int height)
    {
        VideoFormat f = VideoFormat.For(w, h, small);
        Assert.Equal((width, height), (f.Width, f.Height));
        Assert.InRange(f.BitsPerSecond, 400_000, 12_000_000);
    }
}

public sealed class Mp4FinisherTests : IDisposable
{
    // A real recording from Windows: 320 by 240, six pieces and then no end, as after a crash.
    private static readonly byte[] Recorded = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Recording", "pieces.mp4"));
    private readonly string _folder = Directory.CreateTempSubdirectory("tailspen-test").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Save(ReadOnlySpan<byte> bytes, string name = "Lesson.unfinished.mp4")
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static List<(string Name, long At, long Size)> Boxes(byte[] b)
    {
        List<(string, long, long)> found = [];
        for (long at = 0; at + 8 <= b.Length;)
        {
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan((int)at));
            if (size == 1) size = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(b.AsSpan((int)at + 8));
            found.Add((System.Text.Encoding.Latin1.GetString(b, (int)at + 4, 4), at, size));
            at += size;
        }
        return found;
    }

    [Fact]
    public void Becomes_an_ordinary_video()
    {
        string path = Save(Recorded);
        Mp4Finisher.Result result = Mp4Finisher.Finish(path)!;
        byte[] after = File.ReadAllBytes(path);
        List<(string Name, long At, long Size)> boxes = Boxes(after);
        Assert.Equal(["ftyp", "mdat", "moov"], boxes.Select(b => b.Name));
        Assert.Equal(after.Length, boxes[2].At + boxes[2].Size);
        Assert.True(result.Length > TimeSpan.FromSeconds(1));
        Assert.InRange(result.SoundOff.TotalSeconds, -0.1, 0.1);
        // Nothing but the 16 bytes at the start has changed.
        Assert.Equal(Recorded[40..], after[40..Recorded.Length]);
    }

    [Fact]
    public void The_picture_starts_with_the_sound()
    {
        // Windows stores the first picture one picture late, because of the order they are decoded in.
        string path = Save(Recorded);
        Mp4Finisher.Finish(path);
        byte[] b = File.ReadAllBytes(path);
        int list = b.AsSpan().IndexOf("elst"u8);
        Assert.Equal(1000, System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(list + 20))); // of 30000
        Assert.Equal(-1, b.AsSpan(list + 4).IndexOf("elst"u8)); // the sound needs none
    }

    [Fact]
    public void A_file_in_use_is_kept_for_the_next_start()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows keeps a file that is open from being renamed
        string path = Save(Recorded);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            string? kept = LessonFiles.Finish(path, out _, out string? problem);
            Assert.Equal(path, kept);
            Assert.NotNull(problem);
        }
        Assert.Single(LessonFiles.Rescue(_folder, _ => { }).Saved);
    }

    [Fact]
    public void A_finished_video_is_left_alone()
    {
        string path = Save(Recorded);
        Mp4Finisher.Finish(path);
        byte[] first = File.ReadAllBytes(path);
        Assert.Null(Mp4Finisher.Finish(path));
        Assert.Equal(first, File.ReadAllBytes(path));
    }

    [Fact]
    public void Can_be_cut_off_anywhere()
    {
        long whole = Mp4Finisher.Finish(Save(Recorded))!.Length.Ticks, last = 0;
        int rescued = 0;
        for (int length = Recorded.Length; length > 0; length -= 1009)
        {
            string path = Save(Recorded.AsSpan(0, length));
            TimeSpan now;
            try { now = Mp4Finisher.Finish(path)!.Length; }
            catch (Mp4Finisher.EmptyException)
            {
                Assert.Equal(Recorded[..length], File.ReadAllBytes(path)); // untouched
                continue;
            }
            rescued++;
            last = now.Ticks;
            Assert.InRange(last, 1, whole);
            Assert.Equal(["ftyp", "mdat", "moov"], Boxes(File.ReadAllBytes(path)).Select(b => b.Name));
        }
        Assert.InRange(rescued, 30, 1000);
    }

    /// <summary>The computer stops between adding the index and the write that puts it to use.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    public void A_finish_that_was_cut_off_can_be_done_again(double index)
    {
        string path = Save(Recorded);
        Mp4Finisher.Finish(path);
        byte[] right = File.ReadAllBytes(path);
        byte[] halfway = [.. Recorded, .. right[Recorded.Length..(Recorded.Length + (int)((right.Length - Recorded.Length) * index))]];
        Mp4Finisher.Finish(Save(halfway));
        Assert.Equal(right, File.ReadAllBytes(path));
    }

    [Fact]
    public void Random_damage_never_does_more_than_fail()
    {
        var random = new Random(4);
        for (int i = 0; i < 3000; i++)
        {
            byte[] broken = [.. Recorded];
            for (int k = 0; k < 20; k++) broken[random.Next(k < 15 ? 1300 : broken.Length)] = (byte)random.Next(256);
            try { Mp4Finisher.Finish(Save(broken)); }
            catch (Exception e) when (e is InvalidDataException or Mp4Finisher.EmptyException) { }
        }
    }

    [Fact]
    public void The_next_start_finishes_what_was_left()
    {
        Save(Recorded, "Lesson 1.unfinished.mp4");
        Save(Recorded.AsSpan(0, 500), "Lesson 2.unfinished.mp4"); // nothing in it
        Save("mine"u8, "Lesson 1.mp4");                           // never replaced
        Save("mine"u8, "holiday.mp4");
        IReadOnlyList<string> saved = LessonFiles.Rescue(_folder, _ => { }).Saved;
        Assert.Equal([Path.Combine(_folder, "Lesson 1 (2).mp4")], saved);
        Assert.Equal(["Lesson 1 (2).mp4", "Lesson 1.mp4", "holiday.mp4"], Directory.GetFiles(_folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Equal("mine"u8, File.ReadAllBytes(Path.Combine(_folder, "Lesson 1.mp4")));
        Assert.Empty(LessonFiles.Rescue(_folder, _ => { }).Saved);
        Assert.Empty(LessonFiles.Rescue(Path.Combine(_folder, "none"), _ => { }).Saved);
    }

    [Fact]
    public void A_damaged_lesson_is_never_deleted()
    {
        byte[] broken = [.. Recorded];
        int first = broken.AsSpan().IndexOf("traf"u8);
        broken.AsSpan(first, 400).Fill(0xFF);
        Save(broken, "Lesson 1.unfinished.mp4");
        LessonFiles.Rescue(_folder, _ => { });
        Assert.Equal(Recorded.Length, new FileInfo(Path.Combine(_folder, "Lesson 1.mp4")).Length);
    }

    /// <summary>The size of a box is wrong, so nothing after it can be found by walking from box to box.</summary>
    [Theory]
    [InlineData("moov", 1, 0u)]
    [InlineData("moof", 1, 0u)]
    [InlineData("moof", 1, 0xFFFFFFFFu)]
    [InlineData("moof", 2, 0u)]
    [InlineData("mdat", 2, 0xFFFFFFFFu)]
    public void Good_video_after_damage_is_never_cut_off(string box, int which, uint size)
    {
        byte[] broken = [.. Recorded];
        int at = (int)Boxes(Recorded).Where(b => b.Name == box).ElementAt(which - 1).At;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(broken.AsSpan(at), size);
        Save(broken, "Lesson 1.unfinished.mp4");
        var (saved, damaged) = LessonFiles.Rescue(_folder, _ => { });
        Assert.Empty(saved);
        Assert.Equal(broken, File.ReadAllBytes(Assert.Single(damaged)));
    }

    [Fact]
    public void A_large_file_without_video_is_kept()
    {
        Save([.. Recorded.AsSpan(0, 500), .. new byte[2_000_000]], "Lesson 1.unfinished.mp4");
        Assert.Single(LessonFiles.Rescue(_folder, _ => { }).Damaged);
    }

    [Fact]
    public void Names_are_never_used_twice()
    {
        var now = new DateTime(2027, 1, 1, 9, 5, 0);
        string first = LessonFiles.New(_folder, now);
        Assert.EndsWith("Lesson 2027-01-01 09-05.unfinished.mp4", first);
        File.WriteAllText(first, "");
        Assert.EndsWith("(2).unfinished.mp4", LessonFiles.New(_folder, now));
    }
}
