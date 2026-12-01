using System.IO.Ports;
using System.Text;
using MutePad.Core;

namespace MutePad;

/// <summary>
/// The board's CH343 USB-serial port. DTR and RTS drive the board's EN and GPIO0 through
/// its auto-download circuit, so both stay de-asserted or opening the port resets the board.
/// </summary>
internal sealed class SerialTransport : IPadTransport
{
    private readonly SerialPort _port;

    public SerialTransport(string portName)
    {
        _port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            DtrEnable = false,
            RtsEnable = false,
            Handshake = Handshake.None,
            Encoding = Encoding.ASCII,
            NewLine = "\n",
            WriteTimeout = 500,
        };
        _port.Open();
        Name = portName;
    }

    public string Name { get; }

    public void WriteLine(string line) => _port.Write(line + "\n");

    public string? ReadLine(int timeoutMs)
    {
        _port.ReadTimeout = Math.Max(1, timeoutMs);
        try
        {
            return _port.ReadLine().TrimEnd('\r');
        }
        catch (TimeoutException)
        {
            return null;  // partial line stays buffered for the next read
        }
    }

    public void DiscardInput() => _port.DiscardInBuffer();

    public void Dispose()
    {
        try
        {
            _port.Close();
        }
        catch (IOException)
        {
            // port already gone (unplugged)
        }
        _port.Dispose();
    }
}

internal sealed class SerialTransportFactory : ITransportFactory
{
    public IPadTransport Open(string port) => new SerialTransport(port);
}
