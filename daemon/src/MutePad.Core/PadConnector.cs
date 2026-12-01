namespace MutePad.Core;

public sealed record PadConnection(IPadTransport Transport, PadSession Session);

/// <summary>Finds the board: tries each candidate port and keeps the first that completes a handshake.</summary>
public sealed class PadConnector
{
    private readonly IPortFinder _finder;
    private readonly ITransportFactory _factory;
    private readonly IClock _clock;
    private readonly Func<PadOptions>? _options;

    public PadConnector(IPortFinder finder, ITransportFactory factory, IClock clock, Func<PadOptions>? options = null)
    {
        _finder = finder;
        _factory = factory;
        _clock = clock;
        _options = options;
    }

    public PadConnection? TryConnect(IMicrophone mic)
    {
        foreach (string port in _finder.FindCandidates())
        {
            IPadTransport transport;
            try
            {
                transport = _factory.Open(port);
            }
            catch (Exception)
            {
                continue;  // in use by another program, vanished, no access, ...
            }

            try
            {
                var session = new PadSession(transport, mic, _clock, _options);
                if (session.Handshake())
                {
                    return new PadConnection(transport, session);
                }
            }
            catch (Exception)
            {
                // link dropped during the handshake
            }
            transport.Dispose();
        }
        return null;
    }
}
