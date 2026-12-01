namespace MutePad.Core;

/// <summary>
/// One connected pad. The host is the source of truth: the session pushes the OS mute
/// state on change and as a heartbeat, and turns touches into mute changes.
///
/// Protocol v2 pads also get the mic name (N), brightness (B), a "no mic" state (SX), the
/// input level while LIVE (L), and send press/release (P/R). v1 pads get exactly the 1.0
/// behaviour: S0/S1 only, silence without a mic, and T for a tap. See docs/protocol.md.
/// </summary>
public sealed class PadSession
{
    private readonly IPadTransport _transport;
    private readonly IMicrophone _mic;
    private readonly IClock _clock;
    private readonly Func<PadOptions> _options;

    private string? _lastState;     // last S line sent: "S0", "S1", "SX" or null
    private long _lastStateMs;
    private string? _lastNameLine;  // v2 only
    private PadOptions? _lastOptions;  // v2 only

    private readonly LevelMeter _meter = new();  // v2, LIVE only
    private int _lastLevel = -1;    // last L value sent; -1 = none since the pad left LIVE
    private long _nextLevelMs;

    public PadSession(IPadTransport transport, IMicrophone mic, IClock clock, Func<PadOptions>? options = null)
    {
        _transport = transport;
        _mic = mic;
        _clock = clock;
        _options = options ?? (() => PadOptions.Default);
    }

    /// <summary>What the pad reported in the handshake; null before a successful handshake.</summary>
    public PadInfo? Info { get; private set; }

    private bool IsV2 => Info is { Version: >= 2 };

    /// <summary>The mute state most recently sent, or null if none is current (no mic).</summary>
    public bool? LastSent => _lastState switch
    {
        "S1" => true,
        "S0" => false,
        _ => null,
    };

    /// <summary>
    /// Ask for our highest version first ("HELLO 3": a v2 or v3 pad answers with the lower of
    /// the two), then fall back to v1. Lines that aren't the expected reply (boot banner, stray
    /// output) are ignored.
    /// </summary>
    public bool Handshake()
    {
        _transport.DiscardInput();
        Info = null;
        _lastState = null;
        _lastNameLine = null;
        _lastOptions = null;
        StopLevel();

        // A pad that reboots mid-handshake (reset pressed twice, a bouncing button) would miss
        // the versioned HELLO, answer the v1 fallback, and the session would be stuck on v1. Its
        // boot announcement tells us that happened, so start over; only v2+ pads announce, so
        // the retry will get a versioned reply.
        for (int attempt = 0; attempt < MaxHandshakeAttempts; attempt++)
        {
            _transport.WriteLine(Protocol.HelloVersioned);
            Reply reply = AwaitReply(Protocol.HandshakeV2TimeoutMs, acceptVersion: v => v >= 2 && v <= Protocol.Version);
            if (reply.Rebooted)
            {
                continue;
            }
            if (reply.Info is null)
            {
                // A v1 pad ignores the versioned HELLO. In this phase accept only a v1 reply, so a late
                // versioned reply can't leave the pad (now in v1 mode) and the host disagreeing.
                _transport.WriteLine(Protocol.HelloV1);
                reply = AwaitReply(Protocol.HandshakeTimeoutMs, acceptVersion: v => v == 1);
                if (reply.Rebooted)
                {
                    continue;
                }
            }
            Info = reply.Info;
            return Info is not null;
        }
        return false;
    }

    private const int MaxHandshakeAttempts = 3;

    private readonly record struct Reply(PadInfo? Info, bool Rebooted);

    private Reply AwaitReply(int timeoutMs, Func<int, bool> acceptVersion)
    {
        long deadline = _clock.NowMs + timeoutMs;
        while (true)
        {
            long remaining = deadline - _clock.NowMs;
            if (remaining <= 0)
            {
                return new Reply(null, false);
            }
            string? line = _transport.ReadLine((int)Math.Min(remaining, 100));
            if (line is not null && line.Trim().StartsWith(Protocol.BootPrefix, StringComparison.Ordinal))
            {
                return new Reply(null, true);
            }
            if (PadInfo.TryParseReply(line, out PadInfo info) && acceptVersion(info.Version))
            {
                return new Reply(info, false);
            }
        }
    }

    /// <summary>
    /// One loop iteration: bring the pad up to date, wait up to <paramref name="readTimeoutMs"/>
    /// for a line from it (or until <paramref name="wake"/> is signalled) and act on it, then
    /// bring it up to date again. Throws if the link is lost or the pad restarted.
    /// </summary>
    public void Pump(int readTimeoutMs, WaitHandle? wake = null)
    {
        SyncPad(forceState: false);  // first call sends B, N, S right after the handshake
        SyncLevel();
        string? line = _transport.ReadLine(ReadBudget(readTimeoutMs), wake);
        if (line is not null)
        {
            HandleLine(line.Trim());
        }
        SyncPad(forceState: false);
        SyncLevel();
    }

    /// <summary>While streaming the level, don't sleep past the next sample.</summary>
    private int ReadBudget(int readTimeoutMs)
    {
        if (!IsStreamingLevel)
        {
            return readTimeoutMs;
        }
        long untilSample = _nextLevelMs - _clock.NowMs;
        return (int)Math.Clamp(untilSample, 0, readTimeoutMs);
    }

    private bool IsStreamingLevel => IsV2 && _lastState == "S0";

    private void SyncLevel()
    {
        if (!IsStreamingLevel)
        {
            StopLevel();  // the pad clears its ring when it leaves LIVE
            return;
        }
        long now = _clock.NowMs;
        if (now < _nextLevelMs)
        {
            return;
        }
        float peak = _mic.PeakLevel ?? 0f;
        int level = _meter.Sample(peak);
        if (level != _lastLevel)
        {
            _transport.WriteLine(Protocol.Level(level));
            _lastLevel = level;
        }
        float gain = _mic.PeakGain;
        float ceiling = TopPeak(peak, gain);
        if (IsV3)
        {
            // v3: mark where the bar tops out, when that changes
            int ceilingLevel = LevelMeter.ToLevel(ceiling);
            if (ceilingLevel != _lastCeiling)
            {
                _transport.WriteLine(Protocol.Ceiling(ceilingLevel));
                _lastCeiling = ceilingLevel;
            }
        }
        // v3: flag clipping at the input, rate-limited while it continues
        if (IsV3 && IsClipping(peak, gain, ceiling) && (_lastClipMs is null || now - _lastClipMs >= Protocol.ClipIntervalMs))
        {
            _transport.WriteLine(Protocol.Clip);
            _lastClipMs = now;
        }
        _nextLevelMs = now + Protocol.LevelIntervalMs;
    }

    private void StopLevel()
    {
        _meter.Reset();
        _lastLevel = -1;  // so returning to LIVE sends the current level at once
        _nextLevelMs = 0;
        _lastClipMs = null;
        _lastCeiling = -1;  // resend on returning to LIVE (the pad keeps it, but cheaply safe)
    }

    private long? _lastClipMs;
    private int _lastCeiling = -1;
    private readonly InputCeiling _inputCeiling = new();
    private string? _ceilingDevice;  // the mic _inputCeiling was learned on

    // The highest meter reading the input can produce: its clipping point (learned, see
    // InputCeiling) times any software mic level, which Windows applies before the meter.
    // The meter itself stops at 1. Feeds the learning with this reading first, so the
    // reading that confirms a ceiling already counts as clipping.
    private float TopPeak(float peak, float gain)
    {
        string? device = _mic.DeviceName;
        if (device != _ceilingDevice)
        {
            _inputCeiling.Reset();  // another mic clips somewhere else
            _ceilingDevice = device;
        }
        if (gain >= Protocol.ClipMinGain && peak < Protocol.MeterClamp)
        {
            _inputCeiling.Observe(peak / gain);
        }
        return Math.Clamp(_inputCeiling.Value * gain, 0f, 1f);
    }

    // Clipping = the peak within -0.1 dB of the top. Below the gain floor the signal is too
    // attenuated to tell clipping from loud speech, so don't flag it.
    private static bool IsClipping(float peak, float gain, float top) =>
        peak > 0f && gain >= Protocol.ClipMinGain && peak >= Protocol.ClipPeak * top;

    private bool IsV3 => Info is { Version: >= 3 };

    private void HandleLine(string line)
    {
        PadOptions options = _options();
        switch (line)
        {
            case Protocol.Tap:
                Toggle();
                break;
            case Protocol.Press when options.Mode == PressMode.HoldToTalk:
                SetMuted(false);
                break;
            case Protocol.Press:
                Toggle();
                break;
            case Protocol.Release when options.Mode == PressMode.HoldToTalk:
                SetMuted(true);
                break;
            default:
                if (line.StartsWith(Protocol.BootPrefix, StringComparison.Ordinal))
                {
                    throw new PadRestartedException(line);
                }
                break;  // unknown lines are ignored
        }
    }

    private void Toggle()
    {
        bool? muted = _mic.IsMuted;
        if (muted is not null)
        {
            SetMuted(!muted.Value);
        }
    }

    private void SetMuted(bool muted)
    {
        if (_mic.IsMuted is null)
        {
            return;
        }
        _mic.SetMuted(muted);
        SyncPad(forceState: true);  // always answer a request at once (the pad's tap feedback)
    }

    private void SyncPad(bool forceState)
    {
        if (IsV2)
        {
            PadOptions options = _options();
            if (options != _lastOptions)
            {
                PadOptions? before = _lastOptions;
                bool first = before is null;
                if (first || options.BrightnessLive != before!.BrightnessLive
                    || options.BrightnessMuted != before.BrightnessMuted
                    || options.BrightnessNoHost != before.BrightnessNoHost)
                {
                    _transport.WriteLine(Protocol.Brightness('L', options.BrightnessLive));
                    _transport.WriteLine(Protocol.Brightness('M', options.BrightnessMuted));
                    _transport.WriteLine(Protocol.Brightness('N', options.BrightnessNoHost));
                }
                if (IsV3 && (first || options.EffectiveTheme != before!.EffectiveTheme))
                {
                    foreach (string line in options.EffectiveTheme.ToLines())
                    {
                        _transport.WriteLine(line);
                    }
                }
                if (IsV3 && (first || options.Rotation != before!.Rotation))
                {
                    _transport.WriteLine(Protocol.Rotation(options.Rotation));
                }
                _lastOptions = options;
            }
            string nameLine = Protocol.Name(_mic.DeviceName);
            if (nameLine != _lastNameLine)
            {
                _transport.WriteLine(nameLine);
                _lastNameLine = nameLine;
            }
        }

        bool? muted = _mic.IsMuted;
        string? state = muted is bool m ? Protocol.State(m) : (IsV2 ? Protocol.NoMic : null);
        if (state is null)
        {
            _lastState = null;  // v1 without a mic: stay silent so the pad shows NO HOST
            return;
        }
        long now = _clock.NowMs;
        if (forceState || state != _lastState || now - _lastStateMs >= Protocol.HeartbeatMs)
        {
            _transport.WriteLine(state);
            _lastState = state;
            _lastStateMs = now;
        }
    }
}
