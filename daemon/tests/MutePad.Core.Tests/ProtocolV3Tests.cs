using MutePad.Core;

namespace MutePad.Core.Tests;

/// <summary>Session behaviour against a 3.0 (protocol v3) pad, and v3 features withheld from v2 pads.</summary>
public class PadSessionV3Tests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new() { DeviceName = "Mic" };
    private PadOptions _options = PadOptions.Default;

    private (FakeTransport Board, PadSession Session) Connect(int padVersion)
    {
        var board = new FakeTransport(_clock) { PadVersion = padVersion, Firmware = "3.0.0" };
        var session = new PadSession(board, _mic, _clock, () => _options);
        Assert.True(session.Handshake());
        board.Written.Clear();
        return (board, session);
    }

    private static List<string> Lines(FakeTransport b, char prefix) =>
        b.Written.Where(w => w.Length > 0 && w[0] == prefix).ToList();

    [Fact]
    public void Handshake_negotiates_v3_with_a_v3_pad_and_v2_with_a_v2_pad()
    {
        var (_, v3) = Connect(3);
        Assert.Equal(3, v3.Info!.Version);
        var (_, v2) = Connect(2);
        Assert.Equal(2, v2.Info!.Version);
    }

    [Fact]
    public void After_handshake_sends_B_then_C_then_O_then_N_then_S()
    {
        _mic.IsMuted = true;
        _options = _options with { Theme = PadTheme.Midnight, Rotation = 2 };
        var (board, session) = Connect(3);
        session.Pump(100);
        var expected = new List<string> { "BL12", "BM80", "BN30" };
        expected.AddRange(PadTheme.Midnight.ToLines());
        expected.AddRange(new[] { "O2", "NMic", "S1" });
        Assert.Equal(expected, board.Written);
    }

    [Fact]
    public void Default_options_send_the_classic_theme_and_no_rotation()
    {
        var (board, session) = Connect(3);
        session.Pump(100);
        Assert.Equal(PadTheme.Classic.ToLines(), Lines(board, 'C'));
        Assert.Equal(new[] { "O0" }, Lines(board, 'O'));
    }

    [Fact]
    public void V2_pad_gets_no_theme_rotation_or_clip()
    {
        _options = _options with { Theme = PadTheme.HighContrast, Rotation = 1 };
        _mic.PeakLevel = 1f;
        var (board, session) = Connect(2);
        for (int i = 0; i < 20; i++)
        {
            session.Pump(100);
        }
        Assert.Empty(Lines(board, 'C'));
        Assert.Empty(Lines(board, 'O'));
        Assert.DoesNotContain("K", board.Written);
        Assert.NotEmpty(Lines(board, 'L'));  // v2 still streams the level
    }

    [Fact]
    public void Changing_the_theme_resends_only_the_colours()
    {
        var (board, session) = Connect(3);
        session.Pump(100);
        board.Written.Clear();
        _options = _options with { Theme = PadTheme.ColorBlindSafe };
        session.Pump(100);
        Assert.Equal(PadTheme.ColorBlindSafe.ToLines(), Lines(board, 'C'));
        Assert.Empty(Lines(board, 'B'));
        Assert.Empty(Lines(board, 'O'));
    }

    [Fact]
    public void Changing_rotation_resends_only_the_rotation()
    {
        var (board, session) = Connect(3);
        session.Pump(100);
        board.Written.Clear();
        _options = _options with { Rotation = 3 };
        session.Pump(100);
        Assert.Equal(new[] { "O3" }, Lines(board, 'O'));
        Assert.Empty(Lines(board, 'C'));
        Assert.Empty(Lines(board, 'B'));
    }

    [Fact]
    public void Changing_brightness_resends_only_brightness()
    {
        var (board, session) = Connect(3);
        session.Pump(100);
        board.Written.Clear();
        _options = _options with { BrightnessMuted = 50 };
        session.Pump(100);
        Assert.Equal(new[] { "BL12", "BM50", "BN30" }, Lines(board, 'B'));
        Assert.Empty(Lines(board, 'C'));
        Assert.Empty(Lines(board, 'O'));
    }

    [Fact]
    public void Clipping_sends_K_at_most_every_250ms()
    {
        _mic.PeakLevel = 1f;
        var (board, session) = Connect(3);
        long start = _clock.NowMs;
        while (_clock.NowMs - start < 1000)
        {
            session.Pump(500);  // samples every 50 ms
        }
        int k = board.Written.Count(w => w == "K");
        Assert.InRange(k, 4, 5);  // t = 0, 250, 500, 750 (and 1000 at the edge)
    }

    [Fact]
    public void Clip_uses_the_raw_peak_threshold()
    {
        var (board, session) = Connect(3);
        foreach (float p in new[] { 0.98f, 0.95f, 0.97f, 0.93f, 0.96f, 0.94f })
        {
            _mic.PeakLevel = p;  // up to about -0.18 dBFS: loud speech, not clipping
            session.Pump(500);
        }
        Assert.DoesNotContain("K", board.Written);
        _mic.PeakLevel = Protocol.ClipPeak;
        session.Pump(500);
        Assert.Contains("K", board.Written);
    }

    [Fact]
    public void Clip_threshold_follows_a_software_mic_level()
    {
        _mic.PeakGain = 0.5f;     // Windows scales the input by half before the meter
        var (board, session) = Connect(3);
        foreach (float p in new[] { 0.48f, 0.45f, 0.47f, 0.44f, 0.46f, 0.43f })
        {
            _mic.PeakLevel = p;   // loud speech, under the scaled full scale
            session.Pump(500);
        }
        Assert.DoesNotContain("K", board.Written);
        _mic.PeakLevel = 0.5f;    // the input is at full scale
        session.Pump(500);
        Assert.Contains("K", board.Written);
    }

    [Fact]
    public void Mic_level_marker_is_sent_in_LIVE_and_when_the_level_changes()
    {
        _mic.PeakGain = 1f;
        var (board, session) = Connect(3);
        session.Pump(500);
        Assert.Equal(new[] { "G100" }, Lines(board, 'G'));  // full gain: nothing to mark

        _mic.PeakGain = 0.5f;  // -6 dB on a -60..0 dB ring = 90
        for (int i = 0; i < 4; i++)
        {
            session.Pump(500);
        }
        Assert.Equal(new[] { "G100", "G90" }, Lines(board, 'G'));

        _mic.PeakGain = 4f;  // a boost above 0 dB: the meter still tops out at full scale
        session.Pump(500);
        Assert.Equal(new[] { "G100", "G90", "G100" }, Lines(board, 'G'));
    }

    [Fact]
    public void A_codec_that_clips_below_full_scale_is_learned()
    {
        // The tested USB codec at 55 %: +0.38 dB of software gain, clipping at a meter
        // reading of 0.7337 (about -2.7 dBFS), far under the 0 dBFS threshold
        _mic.PeakGain = 1.0442f;
        var (board, session) = Connect(3);
        _mic.PeakLevel = 0.55f;  // speech
        session.Pump(500);
        _mic.PeakLevel = 0.7337f;  // clipping
        session.Pump(500);
        session.Pump(500);
        Assert.DoesNotContain("K", board.Written);  // two hits: could still be speech
        session.Pump(500);
        Assert.Contains("K", board.Written);
        Assert.Equal("G96", Lines(board, 'G').Last());  // the bar tops out at -2.7 dBFS
    }

    [Fact]
    public void A_new_mic_forgets_the_learned_clipping_point()
    {
        var (board, session) = Connect(3);
        _mic.PeakLevel = 0.7f;
        for (int i = 0; i < 4; i++)
        {
            session.Pump(500);
        }
        Assert.Equal("G95", Lines(board, 'G').Last());
        _mic.DeviceName = "Other Mic";
        _mic.PeakLevel = 0.1f;
        session.Pump(500);
        Assert.Equal("G100", Lines(board, 'G').Last());
    }

    [Fact]
    public void Mic_level_marker_is_v3_only()
    {
        _mic.PeakGain = 0.5f;
        var (board, session) = Connect(2);
        for (int i = 0; i < 4; i++)
        {
            session.Pump(500);
        }
        Assert.Empty(Lines(board, 'G'));
    }

    [Fact]
    public void No_clip_when_the_mic_level_is_nearly_zero()
    {
        _mic.PeakGain = 0.005f;
        _mic.PeakLevel = 0.005f;
        var (board, session) = Connect(3);
        for (int i = 0; i < 10; i++)
        {
            session.Pump(500);
        }
        Assert.DoesNotContain("K", board.Written);
    }

    [Fact]
    public void Silence_never_clips()
    {
        _mic.PeakGain = 0f;
        _mic.PeakLevel = 0f;
        var (board, session) = Connect(3);
        for (int i = 0; i < 10; i++)
        {
            session.Pump(500);
        }
        Assert.DoesNotContain("K", board.Written);
    }

    [Fact]
    public void No_clip_while_muted()
    {
        _mic.IsMuted = true;
        _mic.PeakLevel = 1f;
        var (board, session) = Connect(3);
        for (int i = 0; i < 10; i++)
        {
            session.Pump(500);
        }
        Assert.DoesNotContain("K", board.Written);
    }

    [Fact]
    public void Clip_after_unmuting_is_sent_at_once()
    {
        _mic.PeakLevel = 1f;
        var (board, session) = Connect(3);
        session.Pump(500);
        _mic.IsMuted = true;
        session.Pump(500);
        board.Written.Clear();
        _mic.IsMuted = false;  // within 250 ms of the last K, but the clip state was reset
        session.Pump(500);
        Assert.Contains("K", board.Written);
    }
}

public class PadThemeTests
{
    [Fact]
    public void Colour_lines_are_uppercase_hex_in_L_M_N_X_order()
    {
        var lines = PadTheme.Classic.ToLines().ToList();
        Assert.Equal(new[] { "CL1E7B34FFFFFF", "CMD0021BFFFFFF", "CNE69500000000", "CX3D4A66C8D0E0" }, lines);
        Assert.All(lines, l => Assert.Equal(14, l.Length));
    }

    [Fact]
    public void Classic_matches_the_pads_built_in_colours()
    {
        // firmware/components/padcore/include/pad.h PAD_DEFAULT_BG_* / PAD_DEFAULT_FG_*
        Assert.Equal(new ScreenColors(0x1E7B34, 0xFFFFFF), PadTheme.Classic.Live);
        Assert.Equal(new ScreenColors(0xD0021B, 0xFFFFFF), PadTheme.Classic.Muted);
        Assert.Equal(new ScreenColors(0xE69500, 0x000000), PadTheme.Classic.NoHost);
        Assert.Equal(new ScreenColors(0x3D4A66, 0xC8D0E0), PadTheme.Classic.NoMic);
    }

    [Fact]
    public void Built_in_themes_have_unique_names_and_lookup_falls_back_to_classic()
    {
        Assert.Equal(PadTheme.BuiltIn.Count, PadTheme.BuiltIn.Select(t => t.Name).Distinct().Count());
        Assert.Same(PadTheme.Midnight, PadTheme.ByName("midnight"));
        Assert.Same(PadTheme.Classic, PadTheme.ByName("no such theme"));
        Assert.Same(PadTheme.Classic, PadTheme.ByName(null));
    }

    [Theory]
    [InlineData(0, "O0")]
    [InlineData(3, "O3")]
    [InlineData(4, "O0")]
    [InlineData(-1, "O3")]
    public void Rotation_line_wraps_to_quarter_turns(int turns, string expected)
    {
        Assert.Equal(expected, Protocol.Rotation(turns));
    }

    [Fact]
    public void Colours_mask_to_24_bits()
    {
        Assert.Equal("CL00000100FF00", Protocol.Colors('L', 0x7F000001, 0x0000FF00));
    }

    [Fact]
    public void Clip_threshold_is_minus_0_1_dBFS()
    {
        Assert.Equal(-0.1, 20 * Math.Log10(Protocol.ClipPeak), 3);
    }
}
