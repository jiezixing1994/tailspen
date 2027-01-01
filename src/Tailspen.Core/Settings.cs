using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tailspen.Core;

/// <summary>Everything a hotkey can do. See <see cref="Settings.IsGlobal"/> and <see cref="Settings.IsForReplay"/> for when.</summary>
public enum Command
{
    Draw, Freeze, LastFrozen, GhostMode, Record, PauseRecording,
    Leave, Help, Pen, Highlighter, Area, Arrow, Line, Box, Ellipse, GroundCircle, GroundPath, Text, Step, Eraser,
    Undo, Redo, Clear, PreviousColor, NextColor, FadeOnOff, FadeTime,
    Preset1, Preset2, Preset3, Preset4, Preset5,
    Whiteboard, Blackboard, Screenshot, Halo,
    PreviousDrawing, NextDrawing, KeepWithReplay,
}

/// <summary>A key by its place on the keyboard, so the layout stays under the left hand in any language.</summary>
/// <param name="ScanCode">The key's position. 0x29 is the key above Tab.</param>
public readonly record struct KeyChoice(uint ScanCode, bool Ctrl = false, bool Shift = false, bool Alt = false)
{
    public bool IsFunctionKey => ScanCode is >= 0x3B and <= 0x44 or 0x57 or 0x58;

    /// <summary>Alone or with Shift this key writes something, or moves through a text. Taking it from other programs would break typing.</summary>
    public bool IsForTyping => !Ctrl && !Alt && ScanCode is ((>= 0x02 and <= 0x1C) or (>= 0x1E and <= 0x28) or (>= 0x2B and <= 0x35) or 0x37 or 0x39 or (>= 0x47 and <= 0x53) or 0x56 or
        0xE01C or 0xE035 or (>= 0xE047 and <= 0xE053 and not 0xE052)); // the number pad, arrows, Home, End, Page Up and Down, Delete
}

/// <summary>What came of giving a command another key.</summary>
/// <param name="Changed">False if the key was refused.</param>
/// <param name="SwappedWith">The command that had the key and now has the old one.</param>
public readonly record struct KeyChange(bool Changed, Command? SwappedWith = null);

public sealed record ToolSettings(double Size, bool Dashed = false, LineTip Tip = LineTip.None);

/// <summary>A tool saved with its look, picked with one key.</summary>
public sealed record Preset(Tool Tool, uint Color, double Size, bool Dashed, LineTip Tip, bool Fade, double FadeSeconds);

/// <summary>What tailspen remembers between runs. Always pass loaded values through <see cref="Repair"/>.</summary>
public sealed class Settings
{
    public const double MinFade = 1, MaxFade = 60;

    public Tool Tool { get; set; } = Tool.Pen;
    public uint Color { get; set; } = 0xFF3B30;
    public Dictionary<Tool, ToolSettings> Tools { get; set; } = [];
    public List<uint> QuickColors { get; set; } = [];
    public List<Preset> Presets { get; set; } = [];

    public bool Fade { get; set; } = true;
    public double FadeSeconds { get; set; } = 3;

    public bool WheelChangesSize { get; set; } = true;
    public bool ShowHints { get; set; } = true;
    public bool PauseVideoOnFreeze { get; set; } = true;
    public bool StartWithWindows { get; set; }

    /// <summary>The card with the keys was shown at the first start.</summary>
    public bool KeysShown { get; set; }

    public bool GhostMode { get; set; }
    public bool TuckToolbar { get; set; } = true;

    /// <summary>The edge the toolbar sits at, or null if it was dropped in the middle of the screen.</summary>
    public DockEdge? Dock { get; set; } = DockEdge.Top;

    /// <summary>Direction of a toolbar in the middle of the screen. At an edge, the edge decides.</summary>
    public bool DockUpright { get; set; }

    /// <summary>The middle of the bar in physical pixels, or null for the middle of the first monitor.</summary>
    public double? DockX { get; set; }
    public double? DockY { get; set; }

    [JsonIgnore]
    public bool IsDockUpright => Dock?.IsUpright() ?? DockUpright;

    /// <summary>Turns the toolbar. At an edge it moves to a matching one.</summary>
    /// <param name="middle">The middle of the monitor the toolbar is on, so it stays on that monitor.</param>
    public void TurnDock(bool upright, InkPoint? middle)
    {
        if (upright == IsDockUpright) return;
        if (Dock is null) DockUpright = upright;
        else
        {
            Dock = upright ? DockEdge.Left : DockEdge.Top;
            DockAt(middle);
        }
    }

    public void DockAt(InkPoint? center) => (DockX, DockY) = (center?.X, center?.Y);

    public bool Halo { get; set; }
    public uint HaloColor { get; set; } = 0xFFD60A;

    public bool BoardOnAllMonitors { get; set; }
    public bool ScreenshotWholeScreen { get; set; }
    public bool ScreenshotSaves { get; set; } = true;
    public string ScreenshotFolder { get; set; } = "";
    /// <summary>The last frozen drawing and the boards are kept on disk, for the next start.</summary>
    public bool KeepDrawings { get; set; } = true;
    public bool Recap { get; set; }
    public string RecapFolder { get; set; } = "";

    /// <summary>Look for a replay that is open in League.</summary>
    public bool LeagueReplays { get; set; }

    /// <summary>Look for a video that is open in a browser.</summary>
    public bool Videos { get; set; } = true;

    /// <summary>Marks on an open replay or video belong to its clock. Off means ordinary marks there too.</summary>
    public bool KeepWithReplay { get; set; } = true;

    /// <summary>The microphone for recordings: null if the user has not chosen yet, empty for no voice, otherwise its id.</summary>
    public string? RecordMicrophone { get; set; }
    public bool RecordComputerSound { get; set; }

    /// <summary>A small file instead of a sharp picture.</summary>
    public bool RecordSmall { get; set; }
    public string LessonFolder { get; set; } = "";

    /// <summary>Where the last recording went. If tailspen stopped in the middle of it, the next start finishes it there.</summary>
    public string? LastLessonFolder { get; set; }

    /// <summary>The top right corner of the recording card in physical pixels, or null for its usual place.</summary>
    public double? RecorderX { get; set; }
    public double? RecorderY { get; set; }

    public Dictionary<Command, KeyChoice> Keys { get; set; } = [];

    public ToolSettings For(Tool tool) => Tools[tool];

    public static readonly IReadOnlyList<uint> DefaultColors =
    [
        // Bright, to stand out on any video.
        0xFF3B30, 0xFF9500, 0xFFD60A, 0x34C759, 0x00D5C8, 0x32ADE6, 0x0A6CFF, 0x5E5CE6,
        0xAF52DE, 0xFF2D92, 0xFFFFFF, 0x000000, 0xB6FF3C, 0xFF7A59, 0x8E8E93, 0xA2734C,
        // Soft: the drawing colors of WinTool, and one gray.
        0xE58C8C, 0xDCC28A, 0x7CC4AE, 0x7DA9DE, 0xAB9AE0, 0xDB9FBE, 0xE9E4EC, 0x55585E,
    ];

    private static readonly IReadOnlyList<Preset> DefaultPresets =
    [
        new(Tool.Pen, 0xFF3B30, 6, false, LineTip.Arrow, true, 3),
        new(Tool.Arrow, 0xFFFFFF, 6, true, LineTip.Arrow, true, 5),
        new(Tool.Area, 0x32ADE6, 90, false, LineTip.None, true, 5),
        new(Tool.Highlighter, 0xFFD60A, 28, false, LineTip.None, true, 3),
        new(Tool.Step, 0xFF3B30, 48, false, LineTip.None, false, 3),
    ];

    public static readonly IReadOnlyDictionary<Command, KeyChoice> DefaultKeys = new Dictionary<Command, KeyChoice>
    {
        [Command.Draw] = new(0x29), [Command.Freeze] = new(0x29, Ctrl: true), [Command.GhostMode] = new(0x29, Ctrl: true, Shift: true),
        [Command.LastFrozen] = new(0x29, Alt: true),
        // Away from Alt + 1 to 3, so a slip there does not end a recording.
        [Command.Record] = new(0x0B, Alt: true), [Command.PauseRecording] = new(0x0A, Alt: true),
        [Command.Leave] = new(0x01), [Command.Help] = new(0x3B),
        [Command.Pen] = new(0x10), [Command.Highlighter] = new(0x11), [Command.Arrow] = new(0x12), [Command.Eraser] = new(0x13),
        [Command.Line] = new(0x12, Shift: true), [Command.Text] = new(0x14), [Command.Step] = new(0x14, Shift: true),
        [Command.PreviousColor] = new(0x1E), [Command.NextColor] = new(0x1F),
        [Command.FadeOnOff] = new(0x20), [Command.FadeTime] = new(0x21), [Command.Area] = new(0x22),
        [Command.Undo] = new(0x2C), [Command.Redo] = new(0x2D), [Command.Clear] = new(0x2E),
        [Command.Box] = new(0x2F), [Command.Ellipse] = new(0x30),
        [Command.GroundCircle] = new(0x22, Shift: true), [Command.GroundPath] = new(0x2F, Shift: true),
        [Command.Preset1] = new(0x02), [Command.Preset2] = new(0x03), [Command.Preset3] = new(0x04), [Command.Preset4] = new(0x05), [Command.Preset5] = new(0x06),
        [Command.Whiteboard] = new(0x11, Shift: true), [Command.Blackboard] = new(0x30, Shift: true),
        [Command.Screenshot] = new(0x1F, Shift: true), [Command.Halo] = new(0x20, Shift: true),
        [Command.PreviousDrawing] = new(0x02, Alt: true), [Command.NextDrawing] = new(0x03, Alt: true), [Command.KeepWithReplay] = new(0x04, Alt: true),
    };

    /// <summary>True for keys that work while the user is in another app.</summary>
    public static bool IsGlobal(Command command) => command is Command.Draw or Command.Freeze or Command.LastFrozen or Command.GhostMode or Command.Record or Command.PauseRecording;

    /// <summary>True for keys that work while a replay is in view.</summary>
    public static bool IsForReplay(Command command) => command is Command.PreviousDrawing or Command.NextDrawing or Command.KeepWithReplay;

    /// <summary>
    /// False for keys that would take typing away from other programs. Draw may have any key that writes nothing and
    /// the one above Tab. The others outside drawing need Ctrl, Alt or a function key.
    /// </summary>
    public static bool CanHave(Command command, KeyChoice key) => key.ScanCode != 0 && (
        command == Command.Draw ? key == DefaultKeys[command] || !key.IsForTyping :
        !IsGlobal(command) && !IsForReplay(command) || key.Ctrl || key.Alt || key.IsFunctionKey);

    /// <summary>Gives a command another key. If another command has it, the two trade keys.</summary>
    public KeyChange ChangeKey(Command command, KeyChoice key)
    {
        if (!CanHave(command, key)) return new(false);
        Command? other = Keys.Where(k => k.Key != command && k.Value == key).Select(k => (Command?)k.Key).FirstOrDefault();
        if (other is { } owner)
        {
            if (!CanHave(owner, Keys[command])) return new(false, owner);
            Keys[owner] = Keys[command];
        }
        Keys[command] = key;
        return new(true, other);
    }

    public Settings() => Repair();

    /// <summary>Fills gaps and pulls values into range, so an old or hand-edited file cannot break the app.</summary>
    public Settings Repair()
    {
        if (!Enum.IsDefined(Tool)) Tool = Tool.Pen;
        Tools ??= [];
        foreach (Tool tool in Enum.GetValues<Tool>())
        {
            (double min, double max, double normal) = tool.Sizes();
            ToolSettings now = Tools.GetValueOrDefault(tool) ?? new(normal, Tip: tool == Tool.Arrow ? LineTip.Arrow : LineTip.None);
            Tools[tool] = new(
                double.IsFinite(now.Size) ? Math.Clamp(now.Size, min, max) : normal,
                now.Dashed && tool.CanDash(),
                tool.CanHaveTip() && Enum.IsDefined(now.Tip) ? now.Tip : LineTip.None);
        }

        QuickColors = [.. (QuickColors ?? []).Concat(DefaultColors.Skip(QuickColors?.Count ?? 0)).Take(DefaultColors.Count).Select(c => c & 0xFFFFFF)];
        Color &= 0xFFFFFF;
        HaloColor &= 0xFFFFFF;
        if (Dock is { } edge && !Enum.IsDefined(edge)) Dock = DockEdge.Top;
        if (DockX is null || DockY is null) DockAt(null);
        FadeSeconds = RepairFade(FadeSeconds);

        Presets = [.. (Presets ?? []).Concat(DefaultPresets.Skip(Presets?.Count ?? 0)).Take(DefaultPresets.Count)
            .Select((p, i) => p is not null && Enum.IsDefined(p.Tool) ? p with { FadeSeconds = RepairFade(p.FadeSeconds) } : DefaultPresets[i])];

        Keys ??= [];
        foreach ((Command command, KeyChoice key) in DefaultKeys)
            if (!Keys.TryGetValue(command, out KeyChoice chosen) || chosen.ScanCode == 0)
                Keys[command] = Keys.ContainsValue(key) ? FreeKeyLike(key) : key; // the user may have given a new tool's key to another one

        ScreenshotFolder = OrDefault(ScreenshotFolder, Environment.SpecialFolder.MyPictures);
        RecapFolder = OrDefault(RecapFolder, Environment.SpecialFolder.MyDocuments);
        LessonFolder = OrDefault(LessonFolder, Environment.SpecialFolder.MyVideos);
        return this;

        KeyChoice FreeKeyLike(KeyChoice key)
        {
            KeyChoice[] others = [key with { Alt = true }, key with { Ctrl = true }, key with { Ctrl = true, Alt = true }];
            return others.FirstOrDefault(k => !Keys.ContainsValue(k), key);
        }
        static double RepairFade(double s) => double.IsFinite(s) ? Math.Clamp(s, MinFade, MaxFade) : 3;
        static string OrDefault(string? path, Environment.SpecialFolder parent) =>
            string.IsNullOrWhiteSpace(path) ? Path.Combine(Environment.GetFolderPath(parent), "tailspen") : path;
    }
}

/// <summary>Keeps <see cref="Settings"/> in one JSON file.</summary>
public sealed class SettingsFile(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// The file exists but another program kept it closed to us. Nothing is saved then, because that would
    /// replace the user's good settings with defaults.
    /// </summary>
    public bool IsLocked { get; private set; }

    /// <summary>Never throws. A damaged file is set aside as "settings.broken.json" and defaults are used.</summary>
    /// <param name="problem">What went wrong, or null.</param>
    public Settings Load(out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(path)) return new Settings();
            return (JsonSerializer.Deserialize<Settings>(ReadPatiently(), Options) ?? new Settings()).Repair();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
            IsLocked = true;
            return new Settings();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            problem = e.Message;
            try { File.Copy(path, Path.ChangeExtension(path, ".broken.json"), overwrite: true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
            return new Settings();
        }
    }

    /// <summary>A virus scanner or backup can hold the file for a moment just after signing in.</summary>
    private string ReadPatiently()
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception e) when (attempt < 10 && (e is IOException or UnauthorizedAccessException)) { Thread.Sleep(100); }
        }
    }

    /// <summary>Writes a new file and swaps it in, so a crash cannot leave half a file.</summary>
    public void Save(Settings settings)
    {
        if (IsLocked) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string fresh = path + ".new";
        File.WriteAllText(fresh, JsonSerializer.Serialize(settings, Options));
        File.Move(fresh, path, overwrite: true);
    }
}
