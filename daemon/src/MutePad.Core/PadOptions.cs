namespace MutePad.Core;

public enum PressMode
{
    /// <summary>Each press toggles mute.</summary>
    Toggle,

    /// <summary>Press unmutes, release mutes again (push-to-talk).</summary>
    HoldToTalk,
}

/// <summary>User settings that the session applies to the pad. Immutable; replace to change.</summary>
public sealed record PadOptions(
    PressMode Mode = PressMode.Toggle,
    int BrightnessLive = 12,
    int BrightnessMuted = 80,
    int BrightnessNoHost = 30)
{
    public static PadOptions Default { get; } = new();
}

/// <summary>The pad rebooted on its own (it sent its boot announcement mid-session).</summary>
public sealed class PadRestartedException : IOException
{
    public PadRestartedException(string line)
        : base($"pad restarted: {line}")
    {
    }
}
