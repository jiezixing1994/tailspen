using System.Buffers.Binary;

namespace Tailspen.Core.Recording;

/// <summary>
/// Turns a recording written in pieces (a "fragmented" MP4) into an ordinary one, in place. Every piece has a small
/// index of its own. This adds one index for the whole video at the end and then, with a single short write, turns
/// everything before it into plain video data. Until that write the file is still a working recording in pieces, so
/// the computer may stop at any moment. Also rescues a recording whose end is missing.
/// </summary>
/// <remarks>The boxes are described in ISO/IEC 14496-12.</remarks>
public static class Mp4Finisher
{
    private sealed class Track
    {
        public required byte[] Box;      // the "trak" from the start of the file
        public required int Id;
        public required int Scale;       // units in a second
        public uint Length, Size, Flags; // used where a piece does not say
        public readonly List<(uint Length, uint Size, int Shift, bool IsKey)> Samples = [];
        public readonly List<(long Place, int Count)> Chunks = [];
        public long Duration;
    }

    /// <param name="Length">Of the picture.</param>
    /// <param name="SoundOff">How much longer the sound is than the picture.</param>
    public sealed record Result(TimeSpan Length, TimeSpan SoundOff);

    /// <summary>The recording ended before its first piece was written.</summary>
    public sealed class EmptyException : Exception;

    /// <returns>Null if the file was already finished.</returns>
    /// <exception cref="InvalidDataException">There is no video in it.</exception>
    public static Result? Finish(string path)
    {
        try { return FinishFile(path); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException or EndOfStreamException)
        {
            throw new InvalidDataException("The video file is damaged.", e); // numbers in it that cannot be
        }
    }

    private static Result? FinishFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        byte[]? index = null, head = null;
        List<Track> tracks = [];
        bool anyPiece = false;
        long end = 0, second = 0; // the end of the last whole piece, and of the first box
        (long Start, byte[] Box)? piece = null;

        for (long at = 0; Header(file, at) is { } box; at = box.End)
        {
            if (at == 0)
            {
                if (box.Name != "ftyp") throw new InvalidDataException("This is not an MP4 file.");
                second = end = box.End;
                continue;
            }
            if (box.Name == "mdat" && piece is null && index is null) return null; // finished before
            if (box.End > file.Length) break; // cut off
            switch (box.Name)
            {
                case "moov" when index is null:
                    index = Read(file, at, box.End - at);
                    (head, tracks) = Describe(index);
                    end = box.End;
                    break;
                case "moof":
                    piece = (at, Read(file, at, box.End - at));
                    break;
                case "mdat" when piece is { } p:
                    anyPiece = true;
                    if (!AddPiece(tracks, p.Start, p.Box, box.End)) goto done;
                    piece = null;
                    end = box.End;
                    break;
            }
        }
    done:
        // A crash costs only the last piece. With more after it, something in the middle is damaged, and cutting there would destroy good video.
        if (PieceAfter(file, end)) throw new InvalidDataException("The video file is damaged in the middle.");
        if (!anyPiece) throw new EmptyException();
        if (head is null || tracks.All(t => t.Samples.Count == 0)) throw new InvalidDataException("The video file is damaged.");

        byte[] whole = Index(head, tracks, out Result result);
        file.SetLength(end); // takes away half a piece, and the index of an earlier try
        file.Position = end;
        file.Write(whole);
        file.Flush(flushToDisk: true); // the index has to be there before anything relies on it

        // The step that counts: from here to the index everything is video data.
        var cover = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(cover, 1); // "the size follows as 64 bits"
        "mdat"u8.CopyTo(cover.AsSpan(4));
        BinaryPrimitives.WriteInt64BigEndian(cover.AsSpan(8), end - second);
        file.Position = second;
        file.Write(cover);
        file.Flush(flushToDisk: true);
        return result;
    }

    // --- Reading

    /// <summary>Whether another piece begins somewhere after the one that should begin at <paramref name="end"/>.</summary>
    private static bool PieceAfter(FileStream file, long end)
    {
        const int Mark = 16; // the size and name of the piece, then those of its first box
        var block = new byte[1 << 20];
        for (long at = end + 1; at + Mark <= file.Length; at += block.Length - Mark + 1)
        {
            int count = (int)Math.Min(block.Length, file.Length - at);
            file.Position = at;
            file.ReadExactly(block, 0, count);
            for (int i = 4; i + 12 <= count; i++)
            {
                int next = block.AsSpan(i, count - i).IndexOf("moof"u8);
                if (next < 0) break;
                i += next;
                if (i + 12 <= count && block.AsSpan(i + 8, 4).SequenceEqual("mfhd"u8)) return true;
            }
        }
        return false;
    }

    private static (string Name, long End)? Header(FileStream file, long at)
    {
        if (at + 8 > file.Length) return null;
        byte[] h = Read(file, at, Math.Min(16, file.Length - at));
        long size = BinaryPrimitives.ReadUInt32BigEndian(h);
        if (size == 1) size = h.Length == 16 ? BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(8)) : 0;
        return size < 8 || size > long.MaxValue - at ? null : (Name(h, 0), at + size);
    }

    private static byte[] Read(FileStream file, long at, long count)
    {
        if (count > 1 << 26) throw new InvalidDataException("The video file is damaged.");
        var bytes = new byte[count];
        file.Position = at;
        file.ReadExactly(bytes);
        return bytes;
    }

    private static string Name(ReadOnlySpan<byte> b, int box) => System.Text.Encoding.Latin1.GetString(b.Slice(box + 4, 4));
    private static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b[at..]);

    /// <summary>The boxes inside a box, without its own header.</summary>
    private static IEnumerable<(string Name, int At, int Size)> Inside(byte[] b, int at, int size, int skip = 8)
    {
        for (int i = at + skip; i + 8 <= at + size;)
        {
            int length = (int)U32(b, i);
            if (length < 8 || length > at + size - i) throw new InvalidDataException("The video file is damaged.");
            yield return (Name(b, i), i, length);
            i += length;
        }
    }

    private static (int At, int Size) Find(byte[] b, int at, int size, params ReadOnlySpan<string> path)
    {
        foreach (string step in path)
        {
            bool found = false;
            foreach ((string name, int i, int length) in Inside(b, at, size))
                if (name == step)
                {
                    (at, size, found) = (i, length, true);
                    break;
                }
            if (!found) throw new InvalidDataException($"The video file has no {step}.");
        }
        return (at, size);
    }

    private static (byte[] Head, List<Track>) Describe(byte[] index)
    {
        byte[]? head = null;
        List<Track> tracks = [];
        foreach ((string name, int at, int size) in Inside(index, 0, index.Length))
        {
            if (name == "mvhd") head = index[at..(at + size)];
            if (name != "trak") continue;
            byte[] box = index[at..(at + size)];
            int id = (int)U32(box, Find(box, 0, size, "tkhd").At + (box[Find(box, 0, size, "tkhd").At + 8] == 0 ? 20 : 28));
            int clock = Find(box, 0, size, "mdia", "mdhd").At;
            int scale = (int)U32(box, clock + (box[clock + 8] == 0 ? 20 : 28));
            if (scale <= 0) throw new InvalidDataException("The video file is damaged.");
            tracks.Add(new Track { Box = box, Id = id, Scale = scale });
        }
        (int more, int moreSize) = Find(index, 0, index.Length, "mvex");
        foreach ((string name, int at, _) in Inside(index, more, moreSize))
            if (name == "trex" && tracks.Find(t => t.Id == U32(index, at + 12)) is { } track)
                (track.Length, track.Size, track.Flags) = (U32(index, at + 20), U32(index, at + 24), U32(index, at + 28));
        return (head ?? throw new InvalidDataException("The video file has no mvhd."), tracks);
    }

    /// <returns>False if it is damaged. Then none of it is used.</returns>
    private static bool AddPiece(List<Track> tracks, long start, byte[] b, long end)
    {
        List<Action> add = [];
        try
        {
            foreach ((string name, int at, int size) in Inside(b, 0, b.Length))
            {
                if (name != "traf") continue;
                int h = Find(b, at, size, "tfhd").At;
                uint has = U32(b, h + 8) & 0xFFFFFF;
                if (tracks.Find(t => t.Id == U32(b, h + 12)) is not { } track) continue;
                int i = h + 16;
                long data = start;
                (uint length, uint bytes, uint flags) = (track.Length, track.Size, track.Flags);
                if ((has & 1) != 0) { data = BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(i)); i += 8; }
                if ((has & 2) != 0) i += 4;
                if ((has & 8) != 0) { length = U32(b, i); i += 4; }
                if ((has & 0x10) != 0) { bytes = U32(b, i); i += 4; }
                if ((has & 0x20) != 0) flags = U32(b, i);

                foreach ((string run, int r, _) in Inside(b, at, size))
                {
                    if (run != "trun") continue;
                    uint each = U32(b, r + 8) & 0xFFFFFF;
                    int count = (int)U32(b, r + 12), j = r + 16;
                    long place = data;
                    if ((each & 1) != 0) { place = data + (int)U32(b, j); j += 4; }
                    if (count is < 0 or > 100_000) return false;
                    uint? first = null;
                    if ((each & 4) != 0) { first = U32(b, j); j += 4; }
                    var samples = new (uint Length, uint Size, int Shift, bool IsKey)[count];
                    long total = 0;
                    for (int s = 0; s < count; s++)
                    {
                        (uint l, uint z, uint f, int shift) = (length, bytes, s == 0 && first is { } o ? o : flags, 0);
                        if ((each & 0x100) != 0) { l = U32(b, j); j += 4; }
                        if ((each & 0x200) != 0) { z = U32(b, j); j += 4; }
                        if ((each & 0x400) != 0) { f = U32(b, j); j += 4; }
                        if ((each & 0x800) != 0) { shift = (int)U32(b, j); j += 4; }
                        samples[s] = (l, z, shift, (f & 0x10000) == 0);
                        total += z;
                    }
                    if (place < start || place + total > end) return false;
                    data = place + total; // where a following run without a place of its own goes on
                    if (count > 0) add.Add(() => { track.Samples.AddRange(samples); track.Chunks.Add((place, count)); });
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException) { return false; }
        add.ForEach(a => a());
        return true;
    }

    // --- Writing

    private sealed class Writer
    {
        private readonly MemoryStream _to = new();
        public byte[] Bytes => _to.ToArray();
        public void Raw(ReadOnlySpan<byte> b) => _to.Write(b);
        public void U32(long v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, checked((uint)v)); _to.Write(b); }
        public void I64(long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); _to.Write(b); }

        public void Box(string name, Action inside)
        {
            long at = _to.Position;
            U32(0);
            Raw(System.Text.Encoding.Latin1.GetBytes(name));
            inside();
            long end = _to.Position;
            _to.Position = at;
            U32(end - at);
            _to.Position = end;
        }
    }

    private static byte[] Index(byte[] head, List<Track> tracks, out Result result)
    {
        foreach (Track t in tracks) t.Duration = t.Samples.Sum(s => (long)s.Length);
        int scale = (int)U32(head, head[8] == 0 ? 20 : 28);
        long InMovie(Track t) => (long)((Int128)t.Duration * scale / t.Scale);
        long longest = tracks.Max(InMovie);

        var w = new Writer();
        w.Box("moov", () =>
        {
            w.Raw(WithDuration(head, 24, 32, longest));
            foreach (Track t in tracks.Where(t => t.Samples.Count > 0)) Write(w, t, InMovie(t));
        });

        TimeSpan Length(string kind) => tracks.Find(t => Name(t.Box, Kind(t.Box)) == kind) is { } t ? TimeSpan.FromSeconds((double)t.Duration / t.Scale) : TimeSpan.Zero;
        result = new(Length("vide"), Length("soun") - Length("vide"));
        return w.Bytes;

        static int Kind(byte[] track) => Find(track, 0, track.Length, "mdia", "hdlr").At + 12; // the kind is 4 bytes further on
    }

    /// <summary>A copy of a header with another duration. It is stored in 32 or 64 bits, by the header's version.</summary>
    private static byte[] WithDuration(ReadOnlySpan<byte> box, int place32, int place64, long duration)
    {
        byte[] copy = box.ToArray();
        if (copy[8] == 0) BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(place32), checked((uint)duration));
        else BinaryPrimitives.WriteInt64BigEndian(copy.AsSpan(place64), duration);
        return copy;
    }

    private static void Write(Writer w, Track t, long inMovie)
    {
        byte[] b = t.Box;
        // Pictures are stored in the order they are decoded, which shifts all of them. Players then start at the first one shown.
        long early = long.MaxValue, decoded = 0;
        foreach (var s in t.Samples)
        {
            early = Math.Min(early, decoded + s.Shift);
            decoded += s.Length;
        }
        w.Box("trak", () =>
        {
            foreach ((string name, int at, int size) in Inside(b, 0, b.Length))
            {
                ReadOnlySpan<byte> box = b.AsSpan(at, size);
                if (name == "tkhd")
                {
                    w.Raw(WithDuration(box, 28, 36, inMovie));
                    if (early != 0) w.Box("edts", () => w.Box("elst", () => { w.U32(1 << 24); w.U32(1); w.I64(inMovie); w.I64(early); w.U32(1 << 16); }));
                }
                else if (name == "mdia") w.Box("mdia", () => Media(at, size));
                else if (name != "edts") w.Raw(box);
            }
        });

        void Media(int at, int size)
        {
            foreach ((string name, int i, int length) in Inside(b, at, size))
                if (name == "mdhd") w.Raw(WithDuration(b.AsSpan(i, length), 24, 32, t.Duration));
                else if (name == "minf") w.Box("minf", () =>
                {
                    foreach ((string inner, int k, int l) in Inside(b, i, length))
                        if (inner == "stbl") w.Box("stbl", () => Samples(Find(b, k, l, "stsd")));
                        else w.Raw(b.AsSpan(k, l));
                });
                else w.Raw(b.AsSpan(i, length));
        }

        void Samples((int At, int Size) description)
        {
            w.Raw(b.AsSpan(description.At, description.Size));
            Table("stts", 0, Runs(t.Samples.Select(s => (long)s.Length)));
            if (t.Samples.Any(s => s.Shift != 0)) Table("ctts", 1, Runs(t.Samples.Select(s => (long)(uint)s.Shift)));
            if (t.Samples.Any(s => !s.IsKey))
                w.Box("stss", () =>
                {
                    int[] keys = [.. t.Samples.Index().Where(s => s.Item.IsKey).Select(s => s.Index + 1)];
                    w.U32(0);
                    w.U32(keys.Length);
                    foreach (int k in keys) w.U32(k);
                });
            w.Box("stsc", () =>
            {
                List<(int Chunk, int Count)> changes = [];
                for (int i = 0; i < t.Chunks.Count; i++)
                    if (changes.Count == 0 || changes[^1].Count != t.Chunks[i].Count) changes.Add((i + 1, t.Chunks[i].Count));
                w.U32(0);
                w.U32(changes.Count);
                foreach ((int chunk, int count) in changes) { w.U32(chunk); w.U32(count); w.U32(1); }
            });
            w.Box("stsz", () =>
            {
                w.U32(0);
                w.U32(0);
                w.U32(t.Samples.Count);
                foreach (var s in t.Samples) w.U32(s.Size);
            });
            w.Box("co64", () =>
            {
                w.U32(0);
                w.U32(t.Chunks.Count);
                foreach ((long place, _) in t.Chunks) w.I64(place);
            });
        }

        void Table(string name, int version, List<(long Value, int Count)> runs) => w.Box(name, () =>
        {
            w.U32((long)version << 24);
            w.U32(runs.Count);
            foreach ((long value, int count) in runs) { w.U32(count); w.U32(value); }
        });
    }

    private static List<(long Value, int Count)> Runs(IEnumerable<long> values)
    {
        List<(long Value, int Count)> runs = [];
        foreach (long v in values)
            if (runs.Count > 0 && runs[^1].Value == v) runs[^1] = (v, runs[^1].Count + 1);
            else runs.Add((v, 1));
        return runs;
    }
}
