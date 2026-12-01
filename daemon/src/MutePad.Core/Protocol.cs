using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MutePad.Core;

/// <summary>
/// Serial protocol shared with the firmware. Spec: docs/protocol.md.
/// </summary>
public static class Protocol
{
    public const int Version = 2;

    public const string HelloV1 = "HELLO";
    public const string HelloV2 = "HELLO 2";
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
