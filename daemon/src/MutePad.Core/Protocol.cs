using System.Text.RegularExpressions;

namespace MutePad.Core;

/// <summary>
/// Serial protocol shared with the firmware (firmware/components/padcore/include/proto.h).
/// Host to board: "HELLO", "S1" (muted), "S0" (live). Board to host: "MUTEPAD v1", "T".
/// </summary>
public static class Protocol
{
    public const string Hello = "HELLO";
    public const string HelloReply = "MUTEPAD v1";
    public const string Tap = "T";

    /// <summary>Board shows NO HOST after 3 s of silence, so resend well inside that.</summary>
    public const int HeartbeatMs = 1000;
    public const int HandshakeTimeoutMs = 1500;

    public static string State(bool muted) => muted ? "S1" : "S0";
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
