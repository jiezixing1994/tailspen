using System.Globalization;

namespace Tailspen.Core;

/// <summary>Changes the current tool, color, size and fading. Every change is remembered in the settings.</summary>
public sealed class ToolBox(Settings settings)
{
    /// <summary>Changing the fade time with the wheel ends by itself after this long without a turn.</summary>
    public static readonly TimeSpan FadeTimeIdle = TimeSpan.FromSeconds(2);

    private TimeSpan? _fadeTimeUntil;

    /// <summary>Something changed. The text is a short confirmation to show by the cursor.</summary>
    public event Action<string>? Changed;

    public Settings Settings { get; } = settings;
    public Tool Tool => Settings.Tool;
    public ToolSettings Current => Settings.For(Tool);
    public bool IsSettingFadeTime(TimeSpan now) => _fadeTimeUntil > now;

    public InkStyle Style => new(Tool, Settings.Color, Current.Size,
        Settings.Fade ? TimeSpan.FromSeconds(Settings.FadeSeconds) : null, Current.Dashed, Current.Tip);

    public void Select(Tool tool)
    {
        _fadeTimeUntil = null;
        Settings.Tool = tool;
        Changed?.Invoke(tool.Name());
    }

    public void SetColor(uint rgb)
    {
        Settings.Color = rgb & 0xFFFFFF;
        // Choosing a color means wanting to draw with it.
        if (Tool == Tool.Eraser) Settings.Tool = Tool.Pen;
        Changed?.Invoke("Color");
    }

    /// <param name="step">1 for the next quick color, -1 for the previous one.</param>
    public void StepColor(int step)
    {
        List<uint> colors = Settings.QuickColors;
        int at = colors.IndexOf(Settings.Color);
        SetColor(colors[at < 0 ? 0 : (at + step + colors.Count) % colors.Count]);
    }

    public void SetSize(double size)
    {
        (double min, double max, _) = Tool.Sizes();
        Settings.Tools[Tool] = Current with { Size = Math.Clamp(Math.Round(size), min, max) };
        Changed?.Invoke($"{Tool.Name()} {Current.Size:0} px");
    }

    public void SetDashed(bool dashed)
    {
        Settings.Tools[Tool] = Current with { Dashed = dashed && Tool.CanDash() };
        Changed?.Invoke(Current.Dashed ? "Dashed" : "Solid");
    }

    public void SetTip(LineTip tip)
    {
        Settings.Tools[Tool] = Current with { Tip = Tool.CanHaveTip() ? tip : LineTip.None };
        Changed?.Invoke("Line tip");
    }

    public void SetFade(bool on)
    {
        Settings.Fade = on;
        Changed?.Invoke(on ? $"Fades after {Seconds}" : "Marks stay");
    }

    public void SetFadeSeconds(double seconds)
    {
        Settings.Fade = true;
        Settings.FadeSeconds = Math.Clamp(seconds, Settings.MinFade, Settings.MaxFade);
        Changed?.Invoke($"Fades after {Seconds}");
    }

    /// <summary>The fade time key: the wheel now changes the time. Pressing it again ends that.</summary>
    public void ToggleFadeTime(TimeSpan now)
    {
        _fadeTimeUntil = IsSettingFadeTime(now) ? null : now + FadeTimeIdle;
        Changed?.Invoke(_fadeTimeUntil is null ? $"Fades after {Seconds}" : $"Turn the wheel: {Seconds}");
    }

    /// <summary>A mark was started, so the wheel goes back to changing the size.</summary>
    public void EndFadeTime() => _fadeTimeUntil = null;

    /// <param name="notches">Positive when turned away from the user.</param>
    public void Wheel(int notches, TimeSpan now)
    {
        if (IsSettingFadeTime(now))
        {
            _fadeTimeUntil = now + FadeTimeIdle;
            SetFadeSeconds(Settings.FadeSeconds + notches * (Settings.FadeSeconds + notches * 0.5 <= 5 ? 0.5 : 1));
        }
        else if (Settings.WheelChangesSize && notches != 0)
        {
            // Bigger steps for bigger sizes, so both a thin pen and a wide brush adjust quickly.
            SetSize(Current.Size + notches * Math.Max(1, Math.Round(Current.Size * 0.1)));
        }
    }

    public void UsePreset(int index)
    {
        Preset p = Settings.Presets[index];
        _fadeTimeUntil = null;
        Settings.Tool = p.Tool;
        Settings.Color = p.Color;
        Settings.Tools[p.Tool] = new(p.Size, p.Dashed, p.Tip);
        Settings.Fade = p.Fade;
        Settings.FadeSeconds = p.FadeSeconds;
        Settings.Repair();
        Changed?.Invoke($"Preset {index + 1}: {p.Tool.Name()}");
    }

    public void SavePreset(int index)
    {
        Settings.Presets[index] = new(Tool, Settings.Color, Current.Size, Current.Dashed, Current.Tip, Settings.Fade, Settings.FadeSeconds);
        Changed?.Invoke($"Saved as preset {index + 1}");
    }

    private string Seconds => Settings.FadeSeconds.ToString("0.#", CultureInfo.CurrentCulture) + " s";
}
