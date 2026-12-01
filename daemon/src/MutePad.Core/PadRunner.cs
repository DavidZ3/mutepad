namespace MutePad.Core;

public enum PadLinkState
{
    Searching,
    Connected,
}

public enum MicState
{
    NoDevice,
    Live,
    Muted,
}

/// <param name="MicName">Name of the chosen mic; may be set even when it is unplugged (NoDevice).</param>
/// <param name="Pad">What the connected pad reported in its handshake, or null.</param>
public sealed record PadStatus(PadLinkState Link, string? Port, MicState Mic, string? MicName, PadInfo? Pad = null);

/// <summary>The session was ended on purpose so the link is rebuilt (e.g. after sleep/resume).</summary>
public sealed class ReconnectRequestedException : Exception
{
    public ReconnectRequestedException(string reason)
        : base($"reconnect requested: {reason}")
    {
    }
}

/// <summary>
/// The daemon's main loop: find the board, run a session until the link drops, retry.
/// Run it on a dedicated background thread; it returns when the token is cancelled.
///
/// The loop sleeps until something happens: a line from the pad, a mic change event, a
/// reconnect request or cancellation. <see cref="PumpMs"/> is only the fallback poll and
/// keeps the 1 s heartbeat on time.
/// </summary>
public sealed class PadRunner
{
    public const int PumpMs = 500;
    public const int RetryMs = 2000;

    private readonly PadConnector _connector;
    private readonly Func<IMicrophone> _micFactory;
    private readonly AutoResetEvent _wake = new(false);
    private volatile string? _reconnectReason;
    private PadStatus? _lastStatus;

    /// <param name="micFactory">Called on the runner thread, so COM objects live there.</param>
    public PadRunner(PadConnector connector, Func<IMicrophone> micFactory)
    {
        _connector = connector;
        _micFactory = micFactory;
    }

    /// <summary>Raised on the runner thread whenever the status changes.</summary>
    public event Action<PadStatus>? StatusChanged;

    /// <summary>Raised on the runner thread when a session ends (link failure or a reconnect request).</summary>
    public event Action<Exception>? LinkLost;

    /// <summary>
    /// End the current session (if any) and search again straight away. Safe from any thread.
    /// Used on sleep/resume, where an open COM port handle may be dead without erroring.
    /// </summary>
    public void RequestReconnect(string reason)
    {
        _reconnectReason = reason;
        _wake.Set();
    }

    /// <summary>Wake the loop so changed settings reach the pad now. Safe from any thread.</summary>
    public void Nudge() => _wake.Set();

    public void Run(CancellationToken ct)
    {
        using var cancelWake = ct.Register(() => _wake.Set());
        IMicrophone mic = _micFactory();
        Action onMicChanged = () => _wake.Set();
        mic.Changed += onMicChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _reconnectReason = null;  // a request while not connected needs no action
                Report(PadLinkState.Searching, null, null, mic);
                PadConnection? conn = _connector.TryConnect(mic);
                if (conn is null)
                {
                    WaitWhileReporting(RetryMs, mic, ct);
                    continue;
                }

                using (conn.Transport)
                {
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            if (_reconnectReason is string reason)
                            {
                                throw new ReconnectRequestedException(reason);
                            }
                            conn.Session.Pump(PumpMs, _wake);
                            Report(PadLinkState.Connected, conn.Transport.Name, conn.Session.Info, mic);
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        LinkLost?.Invoke(ex);
                    }
                }
            }
        }
        finally
        {
            mic.Changed -= onMicChanged;
            (mic as IDisposable)?.Dispose();
        }
    }

    private void WaitWhileReporting(int ms, IMicrophone mic, CancellationToken ct)
    {
        // keep the tray icon's mic state current while no board is connected; a mic change
        // or a reconnect request (e.g. resume) cuts the wait short
        long deadline = Environment.TickCount64 + ms;
        while (!ct.IsCancellationRequested)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return;
            }
            bool woken = _wake.WaitOne((int)Math.Min(remaining, 500));
            Report(PadLinkState.Searching, null, null, mic);
            if (woken && _reconnectReason is not null)
            {
                return;  // search now
            }
        }
    }

    private void Report(PadLinkState link, string? port, PadInfo? pad, IMicrophone mic)
    {
        bool? muted = mic.IsMuted;
        var micState = muted switch
        {
            null => MicState.NoDevice,
            true => MicState.Muted,
            false => MicState.Live,
        };
        var status = new PadStatus(link, port, micState, mic.DeviceName, pad);
        if (status != _lastStatus)
        {
            _lastStatus = status;
            StatusChanged?.Invoke(status);
        }
    }
}
