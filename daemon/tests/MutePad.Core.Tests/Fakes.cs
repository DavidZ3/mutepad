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
    public bool AnswerHello { get; set; } = true;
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
        if (line == Protocol.Hello && AnswerHello)
        {
            _incoming.Enqueue(Protocol.HelloReply);
        }
    }

    public string? ReadLine(int timeoutMs)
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
        _clock.Advance(timeoutMs);
        return null;
    }

    public void DiscardInput()
    {
        DiscardCount++;
        _incoming.Clear();
    }

    public void Dispose() => Disposed = true;

    /// <summary>State lines written so far ("S0"/"S1").</summary>
    public List<string> States => Written.Where(w => w is "S0" or "S1").ToList();
}

internal sealed class FakeMic : IMicrophone
{
    public bool? IsMuted { get; set; } = false;
    public string? DeviceName { get; set; } = "Test Mic";
    public int SetCalls { get; private set; }

    public void SetMuted(bool muted)
    {
        SetCalls++;
        if (IsMuted is not null)
        {
            IsMuted = muted;
        }
    }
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
