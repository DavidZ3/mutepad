using System.IO.Ports;
using System.Management;
using MutePad.Core;

namespace MutePad;

/// <summary>
/// Finds COM ports belonging to WCH USB-serial chips (VID 1A86, as on the CH343P).
/// The HELLO handshake then confirms which one is actually the mute pad.
/// </summary>
internal sealed class WmiPortFinder : IPortFinder
{
    private const string Query =
        @"SELECT Name FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\VID_1A86%'";

    public IReadOnlyList<string> FindCandidates()
    {
        var present = new HashSet<string>(SerialPort.GetPortNames(), StringComparer.OrdinalIgnoreCase);
        var ports = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(Query);
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    string? port = PortNames.FromFriendlyName(obj["Name"] as string);
                    if (port is not null && present.Contains(port) && !ports.Contains(port))
                    {
                        ports.Add(port);
                    }
                }
            }
        }
        catch (ManagementException)
        {
            // WMI hiccup (e.g. during resume): no candidates this round, retry later
        }
        return ports;
    }
}
