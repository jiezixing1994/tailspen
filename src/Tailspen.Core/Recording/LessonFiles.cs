namespace Tailspen.Core.Recording;

/// <summary>Names of recordings. One that is still being written says so, so it can be finished after a crash.</summary>
public static class LessonFiles
{
    public const string Unfinished = ".unfinished.mp4";

    /// <summary>Anything this large is kept, even if no video is found in it. Deleting cannot be undone.</summary>
    private const long Smallest = 2_000_000;

    /// <summary>A name that is not taken, for a recording that starts now.</summary>
    public static string New(string folder, DateTime now)
    {
        Directory.CreateDirectory(folder);
        string name = $"Lesson {now:yyyy-MM-dd HH-mm}";
        for (int i = 1; ; i++)
        {
            string path = Path.Combine(folder, i == 1 ? name : $"{name} ({i})");
            if (!File.Exists(path + Unfinished) && !File.Exists(path + ".mp4")) return path + Unfinished;
        }
    }

    /// <summary>Makes it an ordinary video with an ordinary name.</summary>
    /// <param name="problem">Why it stayed a recording in pieces, or null. Most players open that too.</param>
    /// <returns>The video, or null if there was nothing in it. Then the file is gone. The same name as before if another program keeps it open.</returns>
    public static string? Finish(string path, out Mp4Finisher.Result? result, out string? problem)
    {
        result = null;
        problem = null;
        try { result = Patiently(() => Mp4Finisher.Finish(path)); }
        catch (Mp4Finisher.EmptyException) when (new FileInfo(path).Length >= Smallest) { problem = "No video was found in it."; }
        catch (Mp4Finisher.EmptyException)
        {
            File.Delete(path);
            return null;
        }
        catch (InvalidDataException e) { problem = e.Message; } // kept, a person or another program may get something out of it
        catch (IOException e) when (File.Exists(path) && !IsInUse(e)) { problem = e.Message; } // such as a full disk
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
            return path; // still in use. The next start finishes it.
        }

        string plain = path[..^Unfinished.Length], name = plain + ".mp4";
        for (int i = 2; File.Exists(name); i++) name = $"{plain} ({i}).mp4";
        try
        {
            Patiently(() => { File.Move(path, name); return 0; });
            return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
            return path;
        }
    }

    /// <summary>A virus scanner or a backup often opens a new file for a moment.</summary>
    private static T Patiently<T>(Func<T> act)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return act(); }
            catch (Exception e) when (attempt < 20 && (e is UnauthorizedAccessException || e is IOException io && IsInUse(io))) { Thread.Sleep(100); }
        }
    }

    private static bool IsInUse(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;

    /// <summary>Finishes what a crash or a power cut left behind.</summary>
    /// <returns>The videos that were rescued, and the files that were kept but could not be made ordinary videos.</returns>
    public static (IReadOnlyList<string> Saved, IReadOnlyList<string> Damaged) Rescue(string folder, Action<string> log)
    {
        List<string> saved = [], damaged = [];
        string[] left = [];
        try { if (Directory.Exists(folder)) left = Directory.GetFiles(folder, "*" + Unfinished); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"{folder} could not be searched: {e.Message}"); }
        foreach (string path in left)
        {
            try
            {
                if (Finish(path, out _, out string? problem) is { } video && video != path) (problem is null ? saved : damaged).Add(video);
                if (problem is not null) log($"{path} could not be finished: {problem}");
            }
            catch (Exception e) { log($"{path} could not be finished: {e.Message}"); } // one bad file must not keep tailspen from starting
        }
        return (saved, damaged);
    }
}
