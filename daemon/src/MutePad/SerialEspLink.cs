using System.IO.Ports;
using MutePad.Core;

namespace MutePad;

/// <summary>Raw serial access for the ROM bootloader client: bytes, DTR/RTS and baud rate.</summary>
internal sealed class SerialEspLink : IEspLink, IDisposable
{
    private readonly SerialPort _port;

    public SerialEspLink(string portName)
    {
        _port = new SerialPort(portName, EspRomFlasher.InitialBaud, Parity.None, 8, StopBits.One)
        {
            DtrEnable = false,  // GPIO0 released
            RtsEnable = false,  // EN released: opening must not reset the board
            Handshake = Handshake.None,
            WriteTimeout = 2000,
        };
        _port.Open();
    }

    public void Write(ReadOnlySpan<byte> data) => _port.Write(data.ToArray(), 0, data.Length);

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        _port.ReadTimeout = Math.Max(1, timeoutMs);
        byte[] tmp = new byte[buffer.Length];
        try
        {
            int n = _port.Read(tmp, 0, tmp.Length);
            tmp.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
        catch (TimeoutException)
        {
            return 0;
        }
    }

    public void SetDtr(bool asserted) => _port.DtrEnable = asserted;

    public void SetRts(bool asserted) => _port.RtsEnable = asserted;

    public void SetBaud(int baud) => _port.BaudRate = baud;

    public void DiscardInput() => _port.DiscardInBuffer();

    public void Delay(int ms) => Thread.Sleep(ms);

    public void Dispose()
    {
        try
        {
            _port.DtrEnable = false;
            _port.RtsEnable = false;
            _port.Close();
        }
        catch (IOException)
        {
        }
        _port.Dispose();
    }
}
