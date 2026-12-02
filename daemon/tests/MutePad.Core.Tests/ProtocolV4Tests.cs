using MutePad.Core;

namespace MutePad.Core.Tests;

/// <summary>Session behaviour against a 3.1 (protocol v4) pad, and scenes withheld from older pads.</summary>
public class PadSessionV4Tests
{
    private readonly FakeClock _clock = new();
    private readonly FakeMic _mic = new() { DeviceName = "Mic" };
    private PadOptions _options = PadOptions.Default;

    private (FakeTransport Board, PadSession Session) Connect(int padVersion)
    {
        var board = new FakeTransport(_clock) { PadVersion = padVersion, Firmware = "3.1.0" };
        var session = new PadSession(board, _mic, _clock, () => _options);
        Assert.True(session.Handshake());
        board.Written.Clear();
        return (board, session);
    }

    private static List<string> Lines(FakeTransport b, char prefix) =>
        b.Written.Where(w => w.Length > 0 && w[0] == prefix).ToList();

    [Fact]
    public void Handshake_asks_for_v4_and_settles_on_the_pads_version()
    {
        Assert.Equal("HELLO 4", Protocol.HelloVersioned);
        Assert.Equal(4, Connect(4).Session.Info!.Version);
        Assert.Equal(3, Connect(3).Session.Info!.Version);
    }

    [Fact]
    public void After_handshake_sends_B_then_C_then_A_then_O_then_N_then_S()
    {
        _mic.IsMuted = false;
        _options = _options with { Theme = PadTheme.KawaiiMiku, Rotation = 1 };
        var (board, session) = Connect(4);
        session.Pump(100);
        var expected = new List<string> { "BL50", "BM50", "BN50" };
        expected.AddRange(PadTheme.KawaiiMiku.ToLines());
        expected.AddRange(new[] { "A1", "O1", "NMic", "S0" });
        Assert.Equal(expected, board.Written.Where(w => !w.StartsWith('L')).ToList());
    }

    [Fact]
    public void A_plain_theme_turns_the_scene_off()
    {
        var (board, session) = Connect(4);
        session.Pump(100);
        Assert.Equal(new[] { "A0" }, Lines(board, 'A'));
    }

    [Fact]
    public void Switching_themes_sends_A_only_when_the_scene_changes()
    {
        var (board, session) = Connect(4);
        session.Pump(100);
        board.Written.Clear();

        _options = _options with { Theme = PadTheme.KawaiiMiku };
        session.Pump(100);
        Assert.Equal(new[] { "A1" }, Lines(board, 'A'));
        Assert.Equal(PadTheme.KawaiiMiku.ToLines(), Lines(board, 'C'));

        board.Written.Clear();
        _options = _options with { Rotation = 2 };
        session.Pump(100);
        Assert.Empty(Lines(board, 'A'));

        _options = _options with { Theme = PadTheme.SnowMiku };
        session.Pump(100);
        Assert.Equal(new[] { "A0" }, Lines(board, 'A'));
    }

    [Fact]
    public void V3_pad_gets_the_colours_but_no_scene()
    {
        _options = _options with { Theme = PadTheme.KawaiiMiku };
        var (board, session) = Connect(3);
        session.Pump(100);
        Assert.Equal(PadTheme.KawaiiMiku.ToLines(), Lines(board, 'C'));
        Assert.Empty(Lines(board, 'A'));
    }

    [Fact]
    public void Kawaii_Miku_is_the_only_built_in_scene()
    {
        Assert.Equal(PadTheme.MikuScene, PadTheme.KawaiiMiku.Scene);
        Assert.All(PadTheme.BuiltIn.Where(t => t != PadTheme.KawaiiMiku), t => Assert.Equal(PadTheme.NoScene, t.Scene));
        Assert.Same(PadTheme.KawaiiMiku, PadTheme.ByName("kawaii miku"));
    }

    [Theory]
    [InlineData(0, "A0")]
    [InlineData(1, "A1")]
    [InlineData(12, "A9")]
    [InlineData(-3, "A0")]
    public void Scene_line_stays_one_digit(int scene, string expected)
    {
        Assert.Equal(expected, Protocol.Scene(scene));
    }
}
