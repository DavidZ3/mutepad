using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MutePad.Core;

/// <summary>
/// Serial protocol shared with the firmware. Spec: docs/protocol.md.
/// </summary>
public static class Protocol
{
    public const int Version = 4;

    public const string HelloV1 = "HELLO";

    /// <summary>First handshake attempt: our highest version. v2+ pads answer with the lower of the two.</summary>
    public const string HelloVersioned = "HELLO 4";
    public const string HelloReplyV1 = "MUTEPAD v1";
    public const string ReplyPrefix = "MUTEPAD v";
    public const string BootPrefix = "MUTEPAD boot";

    public const string Tap = "T";
    public const string Press = "P";
    public const string Release = "R";
    public const string NoMic = "SX";

    public const int MaxNameLength = 64;

    /// <summary>Board shows NO HOST after 3 s of silence, so resend well inside that.</summary>
    public const int HeartbeatMs = 1000;
    public const int HandshakeV2TimeoutMs = 500;
    public const int HandshakeTimeoutMs = 1500;

    /// <summary>L lines: at most one per interval (20 per second), only while LIVE.</summary>
    public const int LevelIntervalMs = 50;

    public static string State(bool muted) => muted ? "S1" : "S0";

    public static string Level(int level) => "L" + Math.Clamp(level, 0, 100).ToString(CultureInfo.InvariantCulture);

    public static string Name(string? deviceName) => "N" + PadText.ToAscii(deviceName, MaxNameLength);

    public static string Brightness(char state, int percent) =>
        $"B{state}{Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture)}";

    // ---------- v3 ----------

    public const string Clip = "K";

    /// <summary>-0.1 dBFS as a linear peak: at or above this the mic is clipping.</summary>
    public const float ClipPeak = 0.98855f;

    /// <summary>Peak meter readings at or above this are clamped at full scale (-0.01 dB).</summary>
    public const float MeterClamp = 0.999f;

    /// <summary>Software mic gain below which clipping isn't flagged (-40 dB).</summary>
    public const float ClipMinGain = 0.01f;

    /// <summary>While clipping continues, send K at most this often.</summary>
    public const int ClipIntervalMs = 250;

    /// <summary>Colours for one screen: 'L' live, 'M' muted, 'N' no host, 'X' no mic.</summary>
    public static string Colors(char screen, int bg, int fg) =>
        $"C{screen}{bg & 0xFFFFFF:X6}{fg & 0xFFFFFF:X6}";

    /// <summary>Quarter turns clockwise, 0..3.</summary>
    public static string Rotation(int quarterTurns) =>
        "O" + (((quarterTurns % 4) + 4) % 4).ToString(CultureInfo.InvariantCulture);

    // ---------- v4 ----------

    /// <summary>Animated scene for the LIVE and MUTED screens, 0 (none) to 9.</summary>
    public static string Scene(int scene) =>
        "A" + Math.Clamp(scene, 0, 9).ToString(CultureInfo.InvariantCulture);
}

/// <summary>What the pad said about itself in the handshake.</summary>
public sealed record PadInfo(int Version, string? Firmware, string? Board)
{
    /// <summary>Parse "MUTEPAD v&lt;n&gt; [key=value ...]". Unknown keys are ignored.</summary>
    public static bool TryParseReply(string? line, out PadInfo info)
    {
        info = new PadInfo(0, null, null);
        if (line is null)
        {
            return false;
        }
        string[] parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "MUTEPAD" || !parts[1].StartsWith('v')
            || !int.TryParse(parts[1].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int version)
            || version < 1)
        {
            return false;
        }
        string? fw = null;
        string? board = null;
        foreach (string field in parts.Skip(2))
        {
            int eq = field.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }
            string key = field[..eq];
            string value = field[(eq + 1)..];
            if (key == "fw")
            {
                fw = value;
            }
            else if (key == "board")
            {
                board = value;
            }
        }
        info = new PadInfo(version, fw, board);
        return true;
    }
}

public static class PadText
{
    /// <summary>
    /// Printable ASCII only (the pad's font): accents are stripped (é to e), anything else
    /// becomes '?'. Trimmed to <paramref name="maxLength"/> characters.
    /// </summary>
    public static string ToAscii(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            sb.Append(c is >= ' ' and <= '~' ? c : '?');
            if (sb.Length == maxLength)
            {
                break;
            }
        }
        return sb.ToString();
    }
}

public static partial class PortNames
{
    [GeneratedRegex(@"\((COM\d+)\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ComSuffix();

    /// <summary>"USB-Enhanced-SERIAL CH343 (COM7)" to "COM7", or null.</summary>
    public static string? FromFriendlyName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        var m = ComSuffix().Match(name);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }
}
