using MutePad.Core;

namespace MutePad.Core.Tests;

public class LevelMeterTests
{
    [Theory]
    [InlineData(0f, 0)]
    [InlineData(-0.5f, 0)]
    [InlineData(float.NaN, 0)]
    [InlineData(0.001f, 0)]     // -60 dB: the floor
    [InlineData(0.0001f, 0)]    // -80 dB: below the floor
    [InlineData(0.0316f, 50)]   // -30 dB: half way
    [InlineData(0.1f, 67)]      // -20 dB
    [InlineData(1f, 100)]       // 0 dB
    [InlineData(2f, 100)]       // clipped
    public void Maps_peak_dbfs_linearly_from_floor_to_full_scale(float peak, int expected)
    {
        Assert.Equal(expected, LevelMeter.ToLevel(peak));
    }

    [Fact]
    public void Rises_instantly_and_falls_gradually()
    {
        var meter = new LevelMeter();
        Assert.Equal(100, meter.Sample(1f));
        Assert.Equal(94, meter.Sample(0f));
        Assert.Equal(88, meter.Sample(0f));
        Assert.Equal(82, meter.Sample(0.1f));  // a quieter peak (67) doesn't cut the fall short
        for (int i = 0; i < 30; i++)
        {
            meter.Sample(0f);
        }
        Assert.Equal(0, meter.Sample(0f));
        Assert.Equal(100, meter.Sample(1f));  // and jumps straight back up
    }
}

public class PadSessionLevelTests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new();
    private FakeTransport _board;
    private PadSession _session;

    public PadSessionLevelTests()
    {
        _board = new FakeTransport(_clock) { PadVersion = 2 };
        _session = new PadSession(_board, _mic, _clock);
        Assert.True(_session.Handshake());
        _board.Written.Clear();
    }

    private List<string> Levels => _board.Written.Where(w => w.StartsWith('L')).ToList();

    private void PumpFor(int ms)
    {
        long end = _clock.NowMs + ms;
        while (_clock.NowMs < end)
        {
            _session.Pump(500);
        }
    }

    [Fact]
    public void Live_streams_level_after_the_state_line()
    {
        _mic.PeakLevel = 0.1f;
        _session.Pump(500);
        int s = _board.Written.IndexOf("S0");
        int l = _board.Written.IndexOf("L67");
        Assert.True(s >= 0 && l > s, string.Join(",", _board.Written));
    }

    [Fact]
    public void Samples_every_50ms_and_only_sends_changes()
    {
        // Peak per pump; each pump waits only until the next sample is due.
        float[] peaks = { 0.1f, 0.1f, 1f, 1f, 1f };
        long start = _clock.NowMs;
        foreach (float peak in peaks)
        {
            _mic.PeakLevel = peak;
            _session.Pump(500);
        }
        Assert.Equal(new[] { "L67", "L100" }, Levels);  // repeats of 67 and 100 aren't resent
        Assert.Equal(peaks.Length * Protocol.LevelIntervalMs, _clock.NowMs - start);
    }

    [Fact]
    public void Read_wait_is_cut_to_the_next_sample_while_live()
    {
        _session.Pump(500);
        long before = _clock.NowMs;
        _session.Pump(500);
        Assert.Equal(Protocol.LevelIntervalMs, _clock.NowMs - before);
    }

    [Fact]
    public void Silence_decays_to_zero_then_stops_sending()
    {
        _mic.PeakLevel = 1f;
        _session.Pump(500);
        _mic.PeakLevel = 0f;
        PumpFor(2000);
        Assert.Equal("L0", Levels.Last());
        int count = Levels.Count;
        PumpFor(1000);
        Assert.Equal(count, Levels.Count);  // nothing new while it stays at 0
    }

    [Fact]
    public void Muted_sends_no_level_and_the_wait_is_not_shortened()
    {
        _mic.IsMuted = true;
        _mic.PeakLevel = 1f;
        _session.Pump(500);
        long before = _clock.NowMs;
        _session.Pump(500);
        Assert.Empty(Levels);
        Assert.Equal(500, _clock.NowMs - before);
    }

    [Fact]
    public void No_mic_sends_no_level()
    {
        _mic.IsMuted = null;
        _mic.PeakLevel = null;
        PumpFor(1000);
        Assert.Empty(Levels);
    }

    [Fact]
    public void Returning_to_live_sends_the_level_again_at_once()
    {
        _mic.PeakLevel = 0.1f;
        _session.Pump(500);                     // L67
        _mic.IsMuted = true;
        PumpFor(300);
        _mic.IsMuted = false;                   // same peak as before
        _session.Pump(500);
        Assert.Equal(new[] { "L67", "L67" }, Levels);
        int s0 = _board.Written.LastIndexOf("S0");
        Assert.True(_board.Written.LastIndexOf("L67") > s0);
    }

    [Fact]
    public void Null_peak_counts_as_silence()
    {
        _mic.PeakLevel = null;
        _session.Pump(500);
        Assert.Equal(new[] { "L0" }, Levels);
    }

    [Fact]
    public void V1_pad_never_gets_level_lines()
    {
        _board = new FakeTransport(_clock) { PadVersion = 1 };
        _session = new PadSession(_board, _mic, _clock);
        Assert.True(_session.Handshake());
        _mic.PeakLevel = 1f;
        PumpFor(1000);
        Assert.Empty(Levels);
    }
}
