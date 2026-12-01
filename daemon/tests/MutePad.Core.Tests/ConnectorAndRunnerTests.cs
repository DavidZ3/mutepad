using MutePad.Core;

namespace MutePad.Core.Tests;

public class PadConnectorTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new();
    private readonly FakeFinder _finder = new();

    [Fact]
    public void Returns_null_when_no_ports()
    {
        var connector = new PadConnector(_finder, new FakeFactory(_ => throw new InvalidOperationException()), _clock);
        Assert.Null(connector.TryConnect(_mic));
    }

    [Fact]
    public void Skips_ports_that_fail_to_open_or_do_not_answer()
    {
        _finder.Ports.AddRange(new[] { "COM3", "COM5", "COM7" });
        var silent = new FakeTransport(_clock, "COM5") { AnswerHello = false };
        var pad = new FakeTransport(_clock, "COM7");
        var factory = new FakeFactory(port => port switch
        {
            "COM3" => throw new UnauthorizedAccessException("in use"),
            "COM5" => silent,
            _ => pad,
        });

        var conn = new PadConnector(_finder, factory, _clock).TryConnect(_mic);

        Assert.NotNull(conn);
        Assert.Same(pad, conn!.Transport);
        Assert.True(silent.Disposed);
        Assert.False(pad.Disposed);
        Assert.Equal(new[] { "COM3", "COM5", "COM7" }, factory.Opened);
    }

    [Fact]
    public void Disposes_transport_when_link_drops_during_handshake()
    {
        _finder.Ports.Add("COM7");
        var flaky = new FakeTransport(_clock, "COM7") { AnswerHello = false, FailOnRead = 1 };
        var conn = new PadConnector(_finder, new FakeFactory(_ => flaky), _clock).TryConnect(_mic);
        Assert.Null(conn);
        Assert.True(flaky.Disposed);
    }
}

public class PortNamesTests
{
    [Theory]
    [InlineData("USB-Enhanced-SERIAL CH343 (COM7)", "COM7")]
    [InlineData("USB-SERIAL CH340 (COM12) ", "COM12")]
    [InlineData("something (com3)", "COM3")]
    [InlineData("USB-Enhanced-SERIAL CH343", null)]
    [InlineData("(COM7) trailing text", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Extracts_com_port_from_friendly_name(string? name, string? expected)
    {
        Assert.Equal(expected, PortNames.FromFriendlyName(name));
    }
}

public class PadRunnerTests
{
    [Fact]
    public void Reconnects_after_link_loss_and_reports_status()
    {
        var clock = new FakeClock();
        var mic = new FakeMic { IsMuted = true, DeviceName = "Interface Mic" };
        var finder = new FakeFinder();
        finder.Ports.Add("COM7");

        int opens = 0;
        var factory = new FakeFactory(port =>
        {
            opens++;
            // A v2 pad answers the handshake on the 1st read, so the first link dies on its
            // 3rd read (inside the session, not the handshake); the second one stays up.
            return new FakeTransport(clock, port) { PadVersion = 2, FailOnRead = opens == 1 ? 3 : null };
        });

        var runner = new PadRunner(new PadConnector(finder, factory, clock), () => mic);
        var statuses = new List<PadStatus>();
        var losses = new List<Exception>();
        using var cts = new CancellationTokenSource();
        runner.LinkLost += losses.Add;
        runner.StatusChanged += s =>
        {
            statuses.Add(s);
            if (opens == 2 && s.Link == PadLinkState.Connected)
            {
                cts.Cancel();
            }
        };

        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "runner did not stop");

        Assert.Equal(2, opens);
        Assert.Single(losses);
        Assert.IsType<IOException>(losses[0]);
        Assert.Equal(
            new[] { PadLinkState.Searching, PadLinkState.Connected, PadLinkState.Searching, PadLinkState.Connected },
            statuses.Select(s => s.Link));
        Assert.All(statuses, s => Assert.Equal(MicState.Muted, s.Mic));
        Assert.Equal("COM7", statuses[1].Port);
        Assert.Equal("Interface Mic", statuses[1].MicName);
    }

    [Fact]
    public void Disposes_microphone_when_stopped()
    {
        var mic = new DisposableMic();
        var runner = new PadRunner(
            new PadConnector(new FakeFinder(), new FakeFactory(_ => throw new IOException()), new FakeClock()),
            () => mic);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(300);
        runner.Run(cts.Token);
        Assert.True(mic.Disposed);
    }

    private sealed class DisposableMic : IMicrophone, IDisposable
    {
        public bool? IsMuted => false;
        public string? DeviceName => "x";
        public bool Disposed { get; private set; }

        public void SetMuted(bool muted)
        {
        }

        public void Dispose() => Disposed = true;
    }
}
