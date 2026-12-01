using System.Reflection;
using MutePad.Core;

namespace MutePad;

/// <summary>Firmware for the pad: the image bundled into this exe by CI, and flashing it.</summary>
internal static class PadUpdater
{
    public const string BoardId = "ws-s3-lcd-1.28";
    private const string BundledResource = "MutePad.firmware.bin";

    /// <summary>This daemon's version without build metadata, e.g. "2.0.0" or "2.0.0-dev".</summary>
    public static string AppVersion
    {
        get
        {
            string v = typeof(PadUpdater).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            int plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }
    }

    /// <summary>The merged firmware image CI embedded in this exe (same version as the daemon), if any.</summary>
    public static byte[]? LoadBundled()
    {
        using Stream? s = typeof(PadUpdater).Assembly.GetManifestResourceStream(BundledResource);
        if (s is null)
        {
            return null;
        }
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Why this pad must not be flashed with our firmware, or null if it may. A v1 (1.0) pad
    /// reports no board ID; 1.0 only ever ran on this board, so it is allowed.
    /// </summary>
    public static string? RefuseReason(string? port, PadInfo? pad)
    {
        if (port is null)
        {
            return "The pad hasn't been found on any serial port yet. Plug it in and wait for the tray to show it.";
        }
        if (pad?.Board is string board && board != BoardId)
        {
            return $"The connected pad reports board '{board}', but this firmware is for '{BoardId}'.";
        }
        return null;
    }

    /// <summary>Runs on the runner thread with the port to itself (see PadRunner.RunExclusiveAsync).</summary>
    public static string Flash(string? port, PadInfo? pad, byte[] image, IProgress<double> progress)
    {
        if (RefuseReason(port, pad) is string reason)
        {
            throw new EspFlashException(reason);
        }
        AppLog.Write($"pad update: flashing {image.Length} bytes on {port}");
        using var link = new SerialEspLink(port!);
        new EspRomFlasher(link, msg => AppLog.Write($"pad update: {msg}"))
            .FlashMergedImage(image, progress: progress);
        AppLog.Write("pad update: done, pad restarting");
        return port!;
    }
}
