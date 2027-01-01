using System.Text;

namespace Tailspen.Core;

/// <summary>Turns on Riot's Replay API: "EnableReplayApi=1" under [General] in League's game.cfg.</summary>
public static class LeagueConfig
{
    private const string Section = "[General]", Name = "EnableReplayApi";

    /// <summary>Where League keeps the file, below its own folder.</summary>
    public static string FileIn(string leagueFolder) => Path.Combine(leagueFolder, "Config", "game.cfg");

    /// <summary>Reads League's folder from Riot's own install record.</summary>
    public static string? FolderFrom(string installRecord)
    {
        string? line = installRecord.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("product_install_full_path:", StringComparison.Ordinal));
        string? path = line?[(line.IndexOf(':') + 1)..].Trim().Trim('"');
        return string.IsNullOrEmpty(path) ? null : path;
    }

    public static bool IsOn(string config) => Enable(config) == config;

    /// <summary>Changes only the one line and keeps everything else as it is.</summary>
    public static string Enable(string config)
    {
        string end = config.Contains("\r\n") ? "\r\n" : "\n";
        List<string> lines = [.. config.Split('\n')]; // a "\r" stays at the end of its line
        int section = lines.FindIndex(l => l.Trim().Equals(Section, StringComparison.OrdinalIgnoreCase));
        if (section < 0) return config + (config.Length == 0 || config.EndsWith('\n') ? "" : end) + Section + end + Name + "=1" + end;

        for (int i = section + 1; i < lines.Count && !lines[i].TrimStart().StartsWith('['); i++)
        {
            string[] parts = lines[i].Split('=', 2);
            if (parts.Length != 2 || !parts[0].Trim().Equals(Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (parts[1].Trim() == "1") return config;
            lines[i] = Name + "=1" + (lines[i].EndsWith('\r') ? "\r" : "");
            return string.Join('\n', lines);
        }
        if (section == lines.Count - 1) return config + end + Name + "=1" + end; // the section is the last line
        lines.Insert(section + 1, Name + "=1" + (end == "\r\n" ? "\r" : ""));
        return string.Join('\n', lines);
    }

    /// <summary>Changes the file and keeps a copy of the one before. Returns false if it was on already.</summary>
    public static bool EnableIn(string path)
    {
        string before = File.ReadAllText(path, Encoding.Latin1); // gives every byte back unchanged
        string after = Enable(before);
        if (after == before) return false;
        File.Copy(path, path + ".tailspen-backup", overwrite: true);
        string fresh = path + ".tailspen-new";
        File.WriteAllText(fresh, after, Encoding.Latin1);
        File.Move(fresh, path, overwrite: true);
        return true;
    }
}
