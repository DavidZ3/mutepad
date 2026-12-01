namespace MutePad.Core;

public enum PressMode
{
    /// <summary>Each press toggles mute.</summary>
    Toggle,

    /// <summary>Press unmutes, release mutes again (push-to-talk).</summary>
    HoldToTalk,
}

/// <summary>User settings that the session applies to the pad. Immutable; replace to change.</summary>
/// <param name="Theme">Colours for v3 pads; null means Classic.</param>
/// <param name="Rotation">Quarter turns clockwise for v3 pads, 0..3.</param>
public sealed record PadOptions(
    PressMode Mode = PressMode.Toggle,
    int BrightnessLive = 12,
    int BrightnessMuted = 80,
    int BrightnessNoHost = 30,
    PadTheme? Theme = null,
    int Rotation = 0)
{
    public static PadOptions Default { get; } = new();

    public PadTheme EffectiveTheme => Theme ?? PadTheme.Classic;
}

/// <summary>The pad rebooted on its own (it sent its boot announcement mid-session).</summary>
public sealed class PadRestartedException : IOException
{
    public PadRestartedException(string line)
        : base($"pad restarted: {line}")
    {
    }
}
