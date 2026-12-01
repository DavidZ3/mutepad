using MutePad.Core;

namespace MutePad.Core.Tests;

public class PadSessionTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new();
    private readonly FakeTransport _board;
    private readonly PadSession _session;

    public PadSessionTests()
    {
        _board = new FakeTransport(_clock);
        _session = new PadSession(_board, _mic, _clock);
    }

    [Fact]
    public void Handshake_with_v1_pad_falls_back_after_trying_v2()
    {
        Assert.True(_session.Handshake());
        Assert.Equal(new[] { Protocol.HelloVersioned, Protocol.HelloV1 }, _board.Written);
        Assert.Equal(1, _session.Info!.Version);
    }

    [Fact]
    public void Handshake_discards_stale_input_first()
    {
        _board.Queue("T", "junk");
        Assert.True(_session.Handshake());
        Assert.Equal(1, _board.DiscardCount);
        Assert.Equal(0, _mic.SetCalls);
    }

    [Fact]
    public void Handshake_ignores_noise_before_the_reply()
    {
        // boot banner and blank lines arrive after HELLO, then the reply with stray whitespace
        var board = new ScriptedHelloBoard(_clock, "ESP-ROM:esp32s3-20210327", "", " MUTEPAD v1\r");
        Assert.True(new PadSession(board, _mic, _clock).Handshake());
    }

    [Fact]
    public void Handshake_times_out_when_board_is_silent()
    {
        _board.AnswerHello = false;
        long start = _clock.NowMs;
        Assert.False(_session.Handshake());
        Assert.True(_clock.NowMs - start >= Protocol.HandshakeTimeoutMs);
    }

    [Fact]
    public void Handshake_rejects_a_different_device()
    {
        var board = new ScriptedHelloBoard(_clock, "OK", "MUTEPAD v2", "hello");
        Assert.False(new PadSession(board, _mic, _clock).Handshake());
    }

    [Fact]
    public void First_pump_sends_current_state_immediately()
    {
        _mic.IsMuted = true;
        _session.Handshake();
        _board.Written.Clear();
        _session.Pump(100);
        Assert.Equal("S1", _board.Written[0]);  // sent before waiting on the read
    }

    [Fact]
    public void Heartbeat_resends_state_every_second_and_no_more_often()
    {
        _session.Pump(100);
        Assert.Single(_board.States);
        for (int i = 0; i < 8; i++)
        {
            _session.Pump(100);  // each empty read advances the clock 100 ms
        }
        Assert.Single(_board.States);  // 900 ms in: no repeat yet
        _session.Pump(100);
        _session.Pump(100);
        Assert.Equal(2, _board.States.Count);
        Assert.All(_board.States, s => Assert.Equal("S0", s));
    }

    [Fact]
    public void Mute_change_from_elsewhere_is_pushed_on_next_pump()
    {
        _session.Pump(100);
        _mic.IsMuted = true;  // e.g. muted in Teams or Windows settings
        _session.Pump(100);
        Assert.Equal(new[] { "S0", "S1" }, _board.States);
    }

    [Fact]
    public void Tap_toggles_mute_and_pushes_new_state_at_once()
    {
        _session.Pump(100);
        _board.Queue(Protocol.Tap);
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
        Assert.Equal(new[] { "S0", "S1" }, _board.States);

        _board.Queue(Protocol.Tap);
        _session.Pump(100);
        Assert.False(_mic.IsMuted);
        Assert.Equal(new[] { "S0", "S1", "S0" }, _board.States);
    }

    [Fact]
    public void Tap_with_carriage_return_still_counts()
    {
        _board.Queue("T\r");
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
    }

    [Fact]
    public void Unknown_lines_are_ignored()
    {
        _board.Queue("t", "TT", "S1", "MUTEPAD v1");
        for (int i = 0; i < 4; i++)
        {
            _session.Pump(100);
        }
        Assert.Equal(0, _mic.SetCalls);
        Assert.False(_mic.IsMuted);
    }

    [Fact]
    public void No_capture_device_sends_nothing_so_board_shows_no_host()
    {
        _mic.IsMuted = null;
        for (int i = 0; i < 30; i++)
        {
            _session.Pump(100);
        }
        Assert.Empty(_board.States);
        Assert.Null(_session.LastSent);
    }

    [Fact]
    public void Tap_without_capture_device_is_ignored()
    {
        _mic.IsMuted = null;
        _board.Queue(Protocol.Tap);
        _session.Pump(100);
        Assert.Equal(0, _mic.SetCalls);
        Assert.Empty(_board.States);
    }

    [Fact]
    public void State_is_sent_again_when_device_comes_back()
    {
        _session.Pump(100);
        _mic.IsMuted = null;
        _session.Pump(100);
        _mic.IsMuted = false;  // same value as before the gap, still re-sent at once
        _session.Pump(100);
        Assert.Equal(new[] { "S0", "S0" }, _board.States);
    }

    [Fact]
    public void Lost_link_throws_out_of_pump()
    {
        _board.FailOnRead = 1;
        Assert.Throws<IOException>(() => _session.Pump(100));
    }

    /// <summary>Board that answers HELLO with a fixed sequence of lines.</summary>
    private sealed class ScriptedHelloBoard : IPadTransport
    {
        private readonly FakeClock _clock;
        private readonly string[] _reply;
        private readonly Queue<string> _incoming = new();

        public ScriptedHelloBoard(FakeClock clock, params string[] reply)
        {
            _clock = clock;
            _reply = reply;
        }

        public string Name => "COM9";

        public void WriteLine(string line)
        {
            if (line == Protocol.HelloV1)
            {
                foreach (var r in _reply)
                {
                    _incoming.Enqueue(r);
                }
            }
        }

        public string? ReadLine(int timeoutMs, WaitHandle? wake = null)
        {
            if (_incoming.Count > 0)
            {
                return _incoming.Dequeue();
            }
            _clock.Advance(timeoutMs);
            return null;
        }

        public void DiscardInput() => _incoming.Clear();

        public void Dispose()
        {
        }
    }
}
