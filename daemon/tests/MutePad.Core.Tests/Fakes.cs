using MutePad.Core;

namespace MutePad.Core.Tests;

internal sealed class FakeClock : IClock
{
    public long NowMs { get; set; } = 10_000;

    public void Advance(long ms) => NowMs += ms;
}

/// <summary>
/// Scripted board. Incoming lines are returned one per ReadLine; an empty read advances
/// the fake clock by the timeout, like a real blocking read would.
/// </summary>
internal sealed class FakeTransport : IPadTransport
{
    private readonly FakeClock _clock;
    private readonly Queue<string> _incoming = new();

    public FakeTransport(FakeClock clock, string name = "COM9")
    {
        _clock = clock;
        Name = name;
    }

    public string Name { get; }
    public List<string> Written { get; } = new();

    /// <summary>When false the pad stays silent, like a port that isn't a pad.</summary>
    public bool AnswerHello { get; set; } = true;

    /// <summary>
    /// Protocol version the simulated firmware speaks. 1 = MutePad 1.0 firmware (ignores
    /// "HELLO 2"), 2 = 2.0 firmware (answers both). Defaults to 1.
    /// </summary>
    public int PadVersion { get; set; } = 1;
    public string Firmware { get; set; } = "2.0.0";
    public bool Disposed { get; private set; }
    public int DiscardCount { get; private set; }

    /// <summary>Throw an IOException on the Nth ReadLine (1-based), like an unplugged port.</summary>
    public int? FailOnRead { get; set; }
    private int _reads;

    public void Queue(params string[] lines)
    {
        foreach (var l in lines)
        {
            _incoming.Enqueue(l);
        }
    }

    public void WriteLine(string line)
    {
        Written.Add(line);
        if (!AnswerHello)
        {
            return;
        }
        if (line == Protocol.HelloV1)
        {
            _incoming.Enqueue(Protocol.HelloReplyV1);
        }
        else if (line.StartsWith("HELLO ", StringComparison.Ordinal) && PadVersion >= 2
                 && int.TryParse(line.AsSpan(6), out int requested))
        {
            // like the firmware: answer with the lower of the two versions
            int version = Math.Min(requested, PadVersion);
            _incoming.Enqueue($"MUTEPAD v{version} fw={Firmware} board=ws-s3-lcd-1.28");
        }
    }

    public string? ReadLine(int timeoutMs, WaitHandle? wake = null)
    {
        _reads++;
        if (FailOnRead == _reads)
        {
            throw new IOException("port gone");
        }
        if (_incoming.Count > 0)
        {
            return _incoming.Dequeue();
        }
        if (wake is not null && wake.WaitOne(0))
        {
            WokenReads++;
            return null;  // woken before the timeout: no time passes
        }
        _clock.Advance(timeoutMs);
        return null;
    }

    /// <summary>Reads that returned early because the wake handle was signalled.</summary>
    public int WokenReads { get; private set; }

    public void DiscardInput()
    {
        DiscardCount++;
        _incoming.Clear();
    }

    public void Dispose() => Disposed = true;

    /// <summary>State lines written so far ("S0"/"S1"/"SX").</summary>
    public List<string> States => Written.Where(w => w is "S0" or "S1" or "SX").ToList();

    /// <summary>Everything written after the handshake lines.</summary>
    public List<string> AfterHandshake => Written.Where(w => !w.StartsWith("HELLO", StringComparison.Ordinal)).ToList();
}

internal sealed class FakeMic : IMicrophone
{
    public bool? IsMuted { get; set; } = false;
    public string? DeviceName { get; set; } = "Test Mic";
    public float? PeakLevel { get; set; } = 0f;
    public float PeakGain { get; set; } = 1f;
    public int? VolumePercent { get; set; } = 100;
    public int SetCalls { get; private set; }

    public void SetMuted(bool muted)
    {
        SetCalls++;
        if (IsMuted is not null)
        {
            IsMuted = muted;
        }
    }

    public event Action? Changed;

    /// <summary>Simulate a mute change made elsewhere (Teams, Windows settings) and its callback.</summary>
    public void ChangeElsewhere(bool? muted)
    {
        IsMuted = muted;
        Changed?.Invoke();
    }

    public int ChangedSubscribers => Changed?.GetInvocationList().Length ?? 0;
}

internal sealed class FakeFinder : IPortFinder
{
    public List<string> Ports { get; } = new();

    public IReadOnlyList<string> FindCandidates() => Ports;
}

internal sealed class FakeFactory : ITransportFactory
{
    private readonly Func<string, IPadTransport> _open;

    public FakeFactory(Func<string, IPadTransport> open) => _open = open;

    public List<string> Opened { get; } = new();

    public IPadTransport Open(string port)
    {
        Opened.Add(port);
        return _open(port);
    }
}
