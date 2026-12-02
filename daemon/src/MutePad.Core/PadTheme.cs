namespace MutePad.Core;

/// <summary>Background and foreground (icon, text, rings) for one pad screen, as 0xRRGGBB.</summary>
public readonly record struct ScreenColors(int Bg, int Fg);

/// <summary>
/// A named set of colours for the pad's four screens, sent to v3 pads as C lines.
/// Themes live on the host; the pad only stores the colours it was last sent.
/// </summary>
public sealed record PadTheme(string Name, ScreenColors Live, ScreenColors Muted, ScreenColors NoHost, ScreenColors NoMic)
{
    /// <summary>No animation: the mic icon and words.</summary>
    public const int NoScene = 0;

    /// <summary>Kawaii pixel-art Christmas Miku (pad firmware scene 1).</summary>
    public const int MikuScene = 1;

    /// <summary>
    /// Animated scene the pad shows on LIVE and MUTED, sent to v4 pads as an A line. Older pads
    /// just get the colours.
    /// </summary>
    public int Scene { get; init; } = NoScene;

    /// <summary>The look of MutePad 1.0/2.0 and the pad's built-in colours.</summary>
    public static PadTheme Classic { get; } = new(
        "Classic",
        Live: new(0x1E7B34, 0xFFFFFF),
        Muted: new(0xD0021B, 0xFFFFFF),
        NoHost: new(0xE69500, 0x000000),
        NoMic: new(0x3D4A66, 0xC8D0E0));

    /// <summary>Blue for live and orange for muted: a pair that stays distinct with red-green colour blindness.</summary>
    public static PadTheme ColorBlindSafe { get; } = new(
        "Colour-blind safe",
        Live: new(0x0B5CAD, 0xFFFFFF),
        Muted: new(0xE66100, 0xFFFFFF),
        NoHost: new(0x5D5D5D, 0xFFFFFF),
        NoMic: new(0x2B2B3A, 0xD0D0E0));

    /// <summary>Maximum contrast: black or saturated backgrounds with bright foregrounds.</summary>
    public static PadTheme HighContrast { get; } = new(
        "High contrast",
        Live: new(0x000000, 0x00FF5A),
        Muted: new(0xFF0000, 0xFFFFFF),
        NoHost: new(0xFFFF00, 0x000000),
        NoMic: new(0x000000, 0xFFFFFF));

    /// <summary>Dark backgrounds with coloured text: easy on the eyes in a dark room.</summary>
    public static PadTheme Midnight { get; } = new(
        "Midnight",
        Live: new(0x06140C, 0x5FD38D),
        Muted: new(0x2A0707, 0xFF5C5C),
        NoHost: new(0x1C1606, 0xE0B040),
        NoMic: new(0x0C1018, 0x8090A8));

    /// <summary>
    /// Icy blue and snow white with a pink muted screen. LIVE stays a mid blue so the yellow
    /// clip warning still reads on it.
    /// </summary>
    public static PadTheme SnowMiku { get; } = new(
        "Snow Miku",
        Live: new(0x1A6FA0, 0xF0FAFF),
        Muted: new(0xE0457B, 0xFFFFFF),
        NoHost: new(0xBFE6F5, 0x0E3A5A),
        NoMic: new(0x1E2A40, 0xA8D8EA));

    /// <summary>
    /// Kawaii pixel-art Miku in a Santa hat: she dances to your voice while LIVE and goes "shh"
    /// while MUTED, with snow falling. Pads before 3.1 show the colours with the mic icon.
    /// </summary>
    public static PadTheme KawaiiMiku { get; } = new(
        "Kawaii Miku",
        Live: new(0x2B2F6B, 0xF0FAFF),
        Muted: new(0x5B2A4E, 0xF0FAFF),
        NoHost: new(0xBFE6F5, 0x0E3A5A),
        NoMic: new(0x1E2A40, 0xA8D8EA))
    {
        Scene = MikuScene,
    };

    public static IReadOnlyList<PadTheme> BuiltIn { get; } = new[] { Classic, ColorBlindSafe, HighContrast, Midnight, SnowMiku, KawaiiMiku };

    /// <summary>A built-in theme by name (case-insensitive), or Classic.</summary>
    public static PadTheme ByName(string? name) =>
        BuiltIn.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Classic;

    /// <summary>The four C lines, in protocol order L, M, N, X.</summary>
    public IEnumerable<string> ToLines()
    {
        yield return Protocol.Colors('L', Live.Bg, Live.Fg);
        yield return Protocol.Colors('M', Muted.Bg, Muted.Fg);
        yield return Protocol.Colors('N', NoHost.Bg, NoHost.Fg);
        yield return Protocol.Colors('X', NoMic.Bg, NoMic.Fg);
    }
}
