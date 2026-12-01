namespace MutePad.Core;

/// <summary>Monotonic millisecond clock (injectable for tests).</summary>
public interface IClock
{
    long NowMs { get; }
}

public sealed class SystemClock : IClock
{
    public long NowMs => Environment.TickCount64;
}

/// <summary>A line-based link to the board. Methods throw when the link is lost.</summary>
public interface IPadTransport : IDisposable
{
    string Name { get; }

    void WriteLine(string line);

    /// <summary>
    /// Next line without its terminator, or null if none arrived within the timeout or
    /// <paramref name="wake"/> was signalled first (a mic change, a reconnect request, ...).
    /// </summary>
    string? ReadLine(int timeoutMs, WaitHandle? wake = null);

    void DiscardInput();
}

/// <summary>Opens a transport on a port name. Throws if the port can't be opened.</summary>
public interface ITransportFactory
{
    IPadTransport Open(string port);
}

/// <summary>Lists serial ports that might be a mute pad, best candidates first.</summary>
public interface IPortFinder
{
    IReadOnlyList<string> FindCandidates();
}

/// <summary>The capture device whose mute state the pad shows and controls.</summary>
public interface IMicrophone
{
    /// <summary>Current mute state, or null when there is no usable capture device.</summary>
    bool? IsMuted { get; }

    void SetMuted(bool muted);

    /// <summary>
    /// Name of the mic being controlled. May still be set while <see cref="IsMuted"/> is null,
    /// e.g. for a chosen mic that is unplugged, so the pad can show which mic is missing.
    /// </summary>
    string? DeviceName { get; }

    /// <summary>Current input peak, 0..1 (linear amplitude), or null when unavailable.</summary>
    float? PeakLevel { get; }

    /// <summary>
    /// Linear gain applied between the input's converter and <see cref="PeakLevel"/>: the mic
    /// level slider when Windows applies it in software, 1 when the device scales in hardware.
    /// A full-scale (clipping) input reads as this value on the peak meter.
    /// </summary>
    float PeakGain => 1f;

    /// <summary>The Windows mic level slider, 0..100 %, or null when unavailable.</summary>
    int? VolumePercent => null;

    /// <summary>
    /// Raised (on any thread) when the mute state or the device may have changed. Listeners
    /// should only signal; the state is read back on the runner thread.
    /// </summary>
    event Action? Changed;
}
