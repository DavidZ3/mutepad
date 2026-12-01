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

/// <summary>
/// The daemon's main loop: find the board, run a session until the link drops, retry.
/// Run it on a dedicated background thread; it returns when the token is cancelled.
/// </summary>
public sealed class PadRunner
{
    public const int PumpMs = 100;     // also the mute polling interval
    public const int RetryMs = 2000;

    private readonly PadConnector _connector;
    private readonly Func<IMicrophone> _micFactory;
    private PadStatus? _lastStatus;

    /// <param name="micFactory">Called on the runner thread, so COM objects live there.</param>
    public PadRunner(PadConnector connector, Func<IMicrophone> micFactory)
    {
        _connector = connector;
        _micFactory = micFactory;
    }

    /// <summary>Raised on the runner thread whenever the status changes.</summary>
    public event Action<PadStatus>? StatusChanged;

    /// <summary>Raised on the runner thread when a session ends because the link failed.</summary>
    public event Action<Exception>? LinkLost;

    public void Run(CancellationToken ct)
    {
        IMicrophone mic = _micFactory();
        try
        {
            while (!ct.IsCancellationRequested)
            {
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
                            conn.Session.Pump(PumpMs);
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
            (mic as IDisposable)?.Dispose();
        }
    }

    private void WaitWhileReporting(int ms, IMicrophone mic, CancellationToken ct)
    {
        // keep the tray icon's mic state current while no board is connected
        for (int waited = 0; waited < ms && !ct.IsCancellationRequested; waited += 200)
        {
            ct.WaitHandle.WaitOne(200);
            Report(PadLinkState.Searching, null, null, mic);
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
