using MutePad.Core;

namespace MutePad.Core.Tests;

/// <summary>Session behaviour against a 2.0 (protocol v2) pad.</summary>
public class PadSessionV2Tests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new() { DeviceName = "Microphone (2- USB Audio CODEC )" };
    private readonly FakeTransport _board;
    private PadOptions _options = PadOptions.Default;
    private readonly PadSession _session;

    public PadSessionV2Tests()
    {
        _board = new FakeTransport(_clock) { PadVersion = 2 };
        _session = new PadSession(_board, _mic, _clock, () => _options);
    }

    private void Connect()
    {
        Assert.True(_session.Handshake());
        _board.Written.Clear();
    }

    [Fact]
    public void Handshake_negotiates_v2_without_fallback()
    {
        long start = _clock.NowMs;
        Assert.True(_session.Handshake());
        Assert.Equal(new[] { Protocol.HelloVersioned }, _board.Written);
        Assert.Equal(new PadInfo(2, "2.0.0", "ws-s3-lcd-1.28"), _session.Info);
        Assert.True(_clock.NowMs - start < Protocol.HandshakeV2TimeoutMs);
    }

    [Fact]
    public void After_handshake_sends_brightness_then_name_then_state()
    {
        _mic.IsMuted = true;
        Connect();
        _session.Pump(100);
        Assert.Equal(
            new[] { "BL50", "BM50", "BN50", "NMicrophone (2- USB Audio CODEC )", "S1" },
            _board.Written);
    }

    [Fact]
    public void No_mic_sends_SX_as_heartbeat()
    {
        _mic.IsMuted = null;
        Connect();
        for (int i = 0; i < 25; i++)
        {
            _session.Pump(100);
        }
        Assert.Equal(new[] { "SX", "SX", "SX" }, _board.States);  // t=0, 1 s, 2 s
        Assert.Null(_session.LastSent);
    }

    [Fact]
    public void Unplugged_mic_still_names_the_missing_device()
    {
        _mic.IsMuted = null;  // chosen mic unplugged; Windows still knows its name
        Connect();
        _session.Pump(100);
        Assert.Contains("NMicrophone (2- USB Audio CODEC )", _board.Written);
        Assert.Contains("SX", _board.Written);
    }

    [Fact]
    public void No_name_at_all_sends_bare_N()
    {
        _mic.DeviceName = null;
        Connect();
        _session.Pump(100);
        Assert.Contains("N", _board.Written);
    }

    [Fact]
    public void Mic_going_away_and_back_switches_between_SX_and_state_at_once()
    {
        Connect();
        _session.Pump(100);
        _mic.IsMuted = null;
        _session.Pump(100);
        _mic.IsMuted = false;
        _session.Pump(100);
        Assert.Equal(new[] { "S0", "SX", "S0" }, _board.States);
    }

    [Fact]
    public void Name_is_resent_only_when_it_changes()
    {
        Connect();
        for (int i = 0; i < 5; i++)
        {
            _session.Pump(100);
        }
        _mic.DeviceName = "Headset (2- Bose QC45)";
        _session.Pump(100);
        _session.Pump(100);
        Assert.Equal(
            new[] { "NMicrophone (2- USB Audio CODEC )", "NHeadset (2- Bose QC45)" },
            _board.Written.Where(w => w.StartsWith('N')));
    }

    [Fact]
    public void Name_is_ascii_and_capped_at_64()
    {
        _mic.DeviceName = "Mikrofon (Réalité Ünïcode ✓) " + new string('x', 100);
        Connect();
        _session.Pump(100);
        string n = _board.Written.Single(w => w.StartsWith('N'));
        Assert.StartsWith("NMikrofon (Realite Unicode ?) xxx", n);
        Assert.Equal(1 + Protocol.MaxNameLength, n.Length);
        Assert.All(n, c => Assert.InRange(c, ' ', '~'));
    }

    [Theory]
    [InlineData(50, 50)]
    [InlineData(12, 10)]
    [InlineData(15, 20)]  // halves round to even: 1.5 -> 2
    [InlineData(84, 80)]
    [InlineData(0, 10)]   // never fully dark
    [InlineData(-5, 10)]
    [InlineData(250, 100)]
    public void Brightness_snaps_to_10_percent_steps(int setting, int sent)
    {
        Assert.Equal(sent, PadOptions.BrightnessStep(setting));
    }

    [Fact]
    public void Changed_options_resend_brightness()
    {
        Connect();
        _session.Pump(100);
        _options = _options with { Brightness = 70 };
        _session.Pump(100);
        _session.Pump(100);
        Assert.Equal(new[] { "BL50", "BM50", "BN50", "BL70", "BM70", "BN70" },
            _board.Written.Where(w => w.StartsWith('B')));  // the same value for every screen, sent once
    }

    [Fact]
    public void Toggle_mode_press_toggles_and_release_does_nothing()
    {
        Connect();
        _session.Pump(100);
        _board.Queue(Protocol.Press);
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
        _board.Queue(Protocol.Release);
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
        Assert.Equal(new[] { "S0", "S1" }, _board.States);
    }

    [Fact]
    public void Hold_to_talk_unmutes_on_press_and_mutes_on_release()
    {
        _options = _options with { Mode = PressMode.HoldToTalk };
        _mic.IsMuted = true;
        Connect();
        _session.Pump(100);
        _board.Queue(Protocol.Press);
        _session.Pump(100);
        Assert.False(_mic.IsMuted);
        _board.Queue(Protocol.Release);
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
        Assert.Equal(new[] { "S1", "S0", "S1" }, _board.States);
    }

    [Fact]
    public void Hold_to_talk_press_while_already_live_still_answers_with_state()
    {
        // the pad's tap feedback waits for an S line after every press
        _options = _options with { Mode = PressMode.HoldToTalk };
        Connect();
        _session.Pump(100);
        _board.Written.Clear();
        _board.Queue(Protocol.Press);
        _session.Pump(100);
        Assert.Equal(new[] { "S0" }, _board.States);
    }

    [Fact]
    public void Tap_from_a_pad_still_in_v1_mode_toggles()
    {
        Connect();
        _board.Queue(Protocol.Tap);
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
    }

    [Fact]
    public void Requests_are_ignored_without_a_mic()
    {
        _mic.IsMuted = null;
        Connect();
        _board.Queue(Protocol.Press, Protocol.Release, Protocol.Tap);
        for (int i = 0; i < 3; i++)
        {
            _session.Pump(100);
        }
        Assert.Equal(0, _mic.SetCalls);
    }

    [Fact]
    public void Boot_announcement_mid_session_ends_it_for_a_fresh_handshake()
    {
        Connect();
        _session.Pump(100);
        _board.Queue("MUTEPAD boot fw=2.0.0 board=ws-s3-lcd-1.28");
        var ex = Assert.Throws<PadRestartedException>(() => _session.Pump(100));
        Assert.IsAssignableFrom<IOException>(ex);
    }

    [Fact]
    public void Woken_pump_pushes_a_mute_change_without_waiting_for_the_timeout()
    {
        Connect();
        _session.Pump(500);
        using var wake = new ManualResetEvent(true);  // a mic change event already fired
        long before = _clock.NowMs;
        _mic.IsMuted = true;
        _session.Pump(500, wake);
        Assert.Equal(before, _clock.NowMs);
        Assert.Equal("S1", _board.States.Last());
    }

    [Fact]
    public void Second_handshake_resends_everything()
    {
        Connect();
        _session.Pump(100);
        Connect();
        _session.Pump(100);
        Assert.Equal(new[] { "BL50", "BM50", "BN50", "NMicrophone (2- USB Audio CODEC )", "S0", "L0" }, _board.Written);
    }
}

/// <summary>A v1 host-side session must keep exactly the 1.0 behaviour on a v1 pad.</summary>
public class PadSessionV1CompatTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new();
    private readonly FakeTransport _board;
    private readonly PadSession _session;

    public PadSessionV1CompatTests()
    {
        _board = new FakeTransport(_clock) { PadVersion = 1 };
        _session = new PadSession(_board, _mic, _clock, () => PadOptions.Default with { Mode = PressMode.HoldToTalk });
        Assert.True(_session.Handshake());
        _board.Written.Clear();
    }

    [Fact]
    public void Sends_no_v2_lines()
    {
        for (int i = 0; i < 15; i++)
        {
            _session.Pump(100);
        }
        _mic.IsMuted = null;
        for (int i = 0; i < 15; i++)
        {
            _session.Pump(100);
        }
        Assert.All(_board.Written, w => Assert.Contains(w, new[] { "S0", "S1" }));
    }

    [Fact]
    public void Tap_toggles_regardless_of_mode()
    {
        _board.Queue(Protocol.Tap);
        _session.Pump(100);
        Assert.True(_mic.IsMuted);
    }
}

public class HandshakeEdgeTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new();

    [Fact]
    public void Late_v2_reply_during_v1_phase_is_not_accepted()
    {
        // The pad answers HELLO 2 too late: by then the host has sent HELLO, the pad
        // switched to v1, and only the v1 reply may complete the handshake.
        var board = new LateReplyBoard(_clock);
        var session = new PadSession(board, _mic, _clock);
        Assert.True(session.Handshake());
        Assert.Equal(1, session.Info!.Version);
    }

    [Theory]
    [InlineData(true)]   // reboot noticed while waiting for the v2 reply
    [InlineData(false)]  // reboot noticed while waiting for the v1 reply
    public void Pad_rebooting_mid_handshake_still_ends_on_v2(bool duringV2Phase)
    {
        // Reset pressed twice: the pad misses HELLO 2 and answers HELLO with v1, but its boot
        // announcement arrives first and must restart the handshake instead of being ignored.
        var board = new RebootingBoard(_clock, duringV2Phase);
        var session = new PadSession(board, _mic, _clock);
        Assert.True(session.Handshake());
        Assert.Equal(2, session.Info!.Version);
    }

    [Fact]
    public void Pad_that_keeps_rebooting_gives_up()
    {
        var board = new RebootingBoard(_clock, duringV2Phase: true) { RebootsLeft = 99 };
        Assert.False(new PadSession(board, _mic, _clock).Handshake());
        Assert.Equal(3, board.Written.Count(w => w == Protocol.HelloVersioned));
    }

    [Fact]
    public void Silent_port_fails_after_both_phases()
    {
        var board = new FakeTransport(_clock) { AnswerHello = false };
        long start = _clock.NowMs;
        Assert.False(new PadSession(board, _mic, _clock).Handshake());
        Assert.True(_clock.NowMs - start >= Protocol.HandshakeV2TimeoutMs + Protocol.HandshakeTimeoutMs);
        Assert.Equal(new[] { Protocol.HelloVersioned, Protocol.HelloV1 }, board.Written);
    }

    [Theory]
    [InlineData("MUTEPAD v2 fw=2.0.0 board=ws-s3-lcd-1.28", 2, "2.0.0", "ws-s3-lcd-1.28")]
    [InlineData("MUTEPAD v1", 1, null, null)]
    [InlineData(" MUTEPAD v2 board=x fw=2.1.0 extra=1 junk\r", 2, "2.1.0", "x")]
    [InlineData("MUTEPAD v3", 3, null, null)]
    public void Parses_handshake_replies(string line, int version, string? fw, string? board)
    {
        Assert.True(PadInfo.TryParseReply(line, out var info));
        Assert.Equal(new PadInfo(version, fw, board), info);
    }

    [Theory]
    [InlineData("MUTEPAD boot fw=2.0.0 board=ws-s3-lcd-1.28")]
    [InlineData("MUTEPAD v")]
    [InlineData("MUTEPAD v0")]
    [InlineData("MUTEPAD v-1")]
    [InlineData("MUTEPAD vx")]
    [InlineData("mutepad v2")]
    [InlineData("OK")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_non_replies(string? line)
    {
        Assert.False(PadInfo.TryParseReply(line, out _));
    }

    /// <summary>
    /// A v2 pad that reboots during the handshake (RebootsLeft times): it misses the HELLO it
    /// was sent, announces its boot, and answers properly afterwards.
    /// </summary>
    private sealed class RebootingBoard : IPadTransport
    {
        private readonly FakeClock _clock;
        private readonly bool _duringV2Phase;
        private readonly Queue<string> _incoming = new();

        public RebootingBoard(FakeClock clock, bool duringV2Phase)
        {
            _clock = clock;
            _duringV2Phase = duringV2Phase;
        }

        public int RebootsLeft { get; set; } = 1;
        public List<string> Written { get; } = new();
        public string Name => "COM9";

        public void WriteLine(string line)
        {
            Written.Add(line);
            bool rebootNow = RebootsLeft > 0
                && (_duringV2Phase ? line == Protocol.HelloVersioned : line == Protocol.HelloV1);
            if (rebootNow)
            {
                RebootsLeft--;
                _incoming.Enqueue("ESP-ROM:esp32s3-20210327");
                _incoming.Enqueue("MUTEPAD boot fw=2.0.0 board=ws-s3-lcd-1.28");
                if (!_duringV2Phase)
                {
                    _incoming.Enqueue(Protocol.HelloReplyV1);  // it then hears HELLO as a fresh v1 pad
                }
                return;
            }
            if (line == Protocol.HelloVersioned && !(_duringV2Phase == false && RebootsLeft > 0))
            {
                if (_duringV2Phase || Written.Count(w => w == Protocol.HelloVersioned) > 1)
                {
                    _incoming.Enqueue("MUTEPAD v2 fw=2.0.0 board=ws-s3-lcd-1.28");
                }
                // in the v1-phase scenario the first HELLO 2 goes unanswered (pad mid-boot)
            }
            else if (line == Protocol.HelloV1)
            {
                _incoming.Enqueue(Protocol.HelloReplyV1);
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

    /// <summary>Answers HELLO 2 only after the host has moved on to HELLO.</summary>
    private sealed class LateReplyBoard : IPadTransport
    {
        private readonly FakeClock _clock;
        private readonly Queue<string> _incoming = new();

        public LateReplyBoard(FakeClock clock) => _clock = clock;

        public string Name => "COM9";

        public void WriteLine(string line)
        {
            if (line == Protocol.HelloV1)
            {
                _incoming.Enqueue("MUTEPAD v2 fw=2.0.0 board=ws-s3-lcd-1.28");  // late reply to HELLO 2
                _incoming.Enqueue(Protocol.HelloReplyV1);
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

public class PadTextTests
{
    [Theory]
    [InlineData("Microphone (2- USB Audio CODEC )", "Microphone (2- USB Audio CODEC )")]
    [InlineData("Micrófono", "Microfono")]
    [InlineData("Mikrofon ✓", "Mikrofon ?")]
    [InlineData("Tab\there", "Tab?here")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Converts_to_printable_ascii(string? input, string expected)
    {
        Assert.Equal(expected, PadText.ToAscii(input, 64));
    }

    [Fact]
    public void Caps_length()
    {
        Assert.Equal(new string('a', 64), PadText.ToAscii(new string('a', 200), 64));
    }
}
