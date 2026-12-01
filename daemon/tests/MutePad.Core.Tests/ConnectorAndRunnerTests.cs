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
    public void Reconnect_request_ends_the_session_and_connects_again()
    {
        // what sleep/resume does: drop a link that may look healthy and build a fresh one
        var clock = new FakeClock();
        var mic = new FakeMic();
        var finder = new FakeFinder();
        finder.Ports.Add("COM7");
        var transports = new List<FakeTransport>();
        var factory = new FakeFactory(port =>
        {
            var t = new FakeTransport(clock, port) { PadVersion = 2 };
            transports.Add(t);
            return t;
        });

        var runner = new PadRunner(new PadConnector(finder, factory, clock), () => mic);
        var losses = new List<Exception>();
        using var cts = new CancellationTokenSource();
        int connects = 0;
        runner.LinkLost += losses.Add;
        runner.StatusChanged += s =>
        {
            if (s.Link != PadLinkState.Connected)
            {
                return;
            }
            if (++connects == 1)
            {
                runner.RequestReconnect("resume");
            }
            else
            {
                cts.Cancel();
            }
        };

        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "runner did not stop");

        Assert.Equal(2, transports.Count);
        Assert.True(transports[0].Disposed);
        var loss = Assert.Single(losses);
        Assert.IsType<ReconnectRequestedException>(loss);
        Assert.Contains("resume", loss.Message);
    }

    [Fact]
    public void Reconnect_request_while_searching_cuts_the_retry_wait_short()
    {
        var finder = new FakeFinder();  // no pad at first
        int searches = 0;
        var factory = new FakeFactory(_ => throw new IOException());
        var countingFinder = new CountingFinder(finder, () => searches++);
        var runner = new PadRunner(new PadConnector(countingFinder, factory, new FakeClock()), () => new FakeMic());
        using var cts = new CancellationTokenSource();

        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        SpinWait.SpinUntil(() => searches >= 1, TimeSpan.FromSeconds(5));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        runner.RequestReconnect("resume");
        Assert.True(SpinWait.SpinUntil(() => searches >= 2, TimeSpan.FromSeconds(5)));
        sw.Stop();
        cts.Cancel();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.True(sw.ElapsedMilliseconds < PadRunner.RetryMs / 2, $"second search took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Mic_change_event_wakes_a_waiting_pump()
    {
        var clock = new FakeClock();
        var mic = new FakeMic();
        var finder = new FakeFinder();
        finder.Ports.Add("COM7");
        var board = new FakeTransport(clock, "COM7") { PadVersion = 2 };
        var runner = new PadRunner(new PadConnector(finder, new FakeFactory(_ => board), clock), () => mic);
        using var cts = new CancellationTokenSource();
        bool changed = false;
        runner.StatusChanged += s =>
        {
            if (s.Link == PadLinkState.Connected && s.Mic == MicState.Live && !changed)
            {
                changed = true;
                mic.ChangeElsewhere(true);  // e.g. muted in Teams; raises Changed
            }
            else if (s.Mic == MicState.Muted)
            {
                cts.Cancel();
            }
        };

        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "runner did not stop");
        Assert.True(board.WokenReads >= 1);
        Assert.Equal("S1", board.States.Last());
        Assert.Equal(0, mic.ChangedSubscribers);  // unsubscribed when the runner stopped
    }

    [Fact]
    public async Task Exclusive_job_gets_the_closed_port_then_the_runner_reconnects()
    {
        var clock = new FakeClock();
        var mic = new FakeMic();
        var finder = new FakeFinder();
        finder.Ports.Add("COM7");
        var transports = new List<FakeTransport>();
        var factory = new FakeFactory(port =>
        {
            var t = new FakeTransport(clock, port) { PadVersion = 2, Firmware = "2.0.0" };
            transports.Add(t);
            return t;
        });
        var runner = new PadRunner(new PadConnector(finder, factory, clock), () => mic);
        using var cts = new CancellationTokenSource();
        var statuses = new List<PadStatus>();
        Task<string>? job = null;
        bool portWasClosedDuringJob = false;
        runner.StatusChanged += s =>
        {
            statuses.Add(s);
            if (s.Link == PadLinkState.Connected && job is null)
            {
                job = runner.RunExclusiveAsync((port, pad) =>
                {
                    portWasClosedDuringJob = transports[0].Disposed;
                    return $"{port} {pad?.Firmware}";
                });
            }
            else if (s.Link == PadLinkState.Connected && transports.Count == 2)
            {
                cts.Cancel();
            }
        };

        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "runner did not stop");

        Assert.NotNull(job);
        Assert.Equal("COM7 2.0.0", await job!);
        Assert.True(portWasClosedDuringJob);
        Assert.Contains(statuses, s => s.Link == PadLinkState.Busy);
        Assert.Equal(2, transports.Count);  // reconnected after the job
    }

    [Fact]
    public async Task Exclusive_job_exception_reaches_the_caller_and_the_runner_carries_on()
    {
        var clock = new FakeClock();
        var finder = new FakeFinder();
        finder.Ports.Add("COM7");
        int opens = 0;
        var factory = new FakeFactory(port =>
        {
            opens++;
            return new FakeTransport(clock, port) { PadVersion = 2 };
        });
        var runner = new PadRunner(new PadConnector(finder, factory, clock), () => new FakeMic());
        using var cts = new CancellationTokenSource();
        Task<int>? job = null;
        runner.StatusChanged += s =>
        {
            if (s.Link == PadLinkState.Connected && job is null)
            {
                job = runner.RunExclusiveAsync<int>((_, _) => throw new EspFlashException("boom"));
            }
            else if (s.Link == PadLinkState.Connected && opens == 2)
            {
                cts.Cancel();
            }
        };
        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        await Assert.ThrowsAsync<EspFlashException>(() => job!);
        Assert.Equal(2, opens);
    }

    [Fact]
    public void Second_exclusive_job_while_one_is_pending_is_refused()
    {
        var runner = new PadRunner(
            new PadConnector(new FakeFinder(), new FakeFactory(_ => throw new IOException()), new FakeClock()),
            () => new FakeMic());
        Task<int> first = runner.RunExclusiveAsync((_, _) => 1);
        Task<int> second = runner.RunExclusiveAsync((_, _) => 2);
        Assert.True(second.IsFaulted);
        Assert.IsType<InvalidOperationException>(second.Exception!.InnerException);
        Assert.False(first.IsCompleted);  // runner not started yet
    }

    [Fact]
    public async Task Job_requested_while_no_pad_was_ever_found_gets_no_port()
    {
        var runner = new PadRunner(
            new PadConnector(new FakeFinder(), new FakeFactory(_ => throw new IOException()), new FakeClock()),
            () => new FakeMic());
        using var cts = new CancellationTokenSource();
        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Task<string> job = runner.RunExclusiveAsync((port, _) => port ?? "none");
        Assert.Same(job, await Task.WhenAny(job, Task.Delay(5000)));  // ran while searching
        Assert.Equal("none", await job);
        cts.Cancel();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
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

    [Fact]
    public void Cancellation_stops_a_runner_that_is_waiting_to_retry()
    {
        var runner = new PadRunner(
            new PadConnector(new FakeFinder(), new FakeFactory(_ => throw new IOException()), new FakeClock()),
            () => new FakeMic());
        using var cts = new CancellationTokenSource();
        var thread = new Thread(() => runner.Run(cts.Token));
        thread.Start();
        Thread.Sleep(100);  // now inside the 2 s retry wait
        var sw = System.Diagnostics.Stopwatch.StartNew();
        cts.Cancel();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.True(sw.ElapsedMilliseconds < 400, $"stop took {sw.ElapsedMilliseconds} ms");
    }

    private sealed class CountingFinder : IPortFinder
    {
        private readonly IPortFinder _inner;
        private readonly Action _onSearch;

        public CountingFinder(IPortFinder inner, Action onSearch)
        {
            _inner = inner;
            _onSearch = onSearch;
        }

        public IReadOnlyList<string> FindCandidates()
        {
            _onSearch();
            return _inner.FindCandidates();
        }
    }

    private sealed class DisposableMic : IMicrophone, IDisposable
    {
        public bool? IsMuted => false;
        public string? DeviceName => "x";
        public float? PeakLevel => 0f;
        public bool Disposed { get; private set; }

        public void SetMuted(bool muted)
        {
        }

        public event Action? Changed
        {
            add { }
            remove { }
        }

        public void Dispose() => Disposed = true;
    }
}
