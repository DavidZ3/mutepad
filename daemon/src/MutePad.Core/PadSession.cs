namespace MutePad.Core;

/// <summary>
/// One connected board. The host is the source of truth: the session pushes the OS mute
/// state on change and as a heartbeat, and turns a tap ("T") into a mute toggle.
/// When there is no capture device it sends nothing, so the board falls back to NO HOST.
/// </summary>
public sealed class PadSession
{
    private readonly IPadTransport _transport;
    private readonly IMicrophone _mic;
    private readonly IClock _clock;

    private bool? _lastSent;
    private long _lastSentMs;

    public PadSession(IPadTransport transport, IMicrophone mic, IClock clock)
    {
        _transport = transport;
        _mic = mic;
        _clock = clock;
    }

    /// <summary>The state most recently sent to the board, or null if none is current.</summary>
    public bool? LastSent => _lastSent;

    /// <summary>Send HELLO and wait for the board's reply, ignoring any other lines.</summary>
    public bool Handshake()
    {
        _transport.DiscardInput();
        _transport.WriteLine(Protocol.Hello);
        long deadline = _clock.NowMs + Protocol.HandshakeTimeoutMs;
        while (true)
        {
            long remaining = deadline - _clock.NowMs;
            if (remaining <= 0)
            {
                return false;
            }
            string? line = _transport.ReadLine((int)Math.Min(remaining, 100));
            if (line is not null && line.Trim() == Protocol.HelloReply)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// One loop iteration: wait up to <paramref name="readTimeoutMs"/> for a line from the
    /// board and act on it, then send the state if it changed or a heartbeat is due.
    /// Throws if the link is lost.
    /// </summary>
    public void Pump(int readTimeoutMs)
    {
        SendStateIfDue(force: false);  // first call pushes the state right after the handshake
        string? line = _transport.ReadLine(readTimeoutMs);
        if (line is not null && line.Trim() == Protocol.Tap)
        {
            Toggle();
        }
        SendStateIfDue(force: false);
    }

    private void Toggle()
    {
        bool? muted = _mic.IsMuted;
        if (muted is null)
        {
            return;
        }
        _mic.SetMuted(!muted.Value);
        SendStateIfDue(force: true);
    }

    private void SendStateIfDue(bool force)
    {
        bool? muted = _mic.IsMuted;
        if (muted is null)
        {
            _lastSent = null;
            return;
        }
        long now = _clock.NowMs;
        bool due = force
            || _lastSent != muted
            || now - _lastSentMs >= Protocol.HeartbeatMs;
        if (!due)
        {
            return;
        }
        _transport.WriteLine(Protocol.State(muted.Value));
        _lastSent = muted;
        _lastSentMs = now;
    }
}
