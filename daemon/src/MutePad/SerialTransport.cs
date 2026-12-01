using System.IO.Ports;
using System.Text;
using MutePad.Core;

namespace MutePad;

/// <summary>
/// The board's CH343 USB-serial port. DTR and RTS drive the board's EN and GPIO0 through
/// its auto-download circuit, so both stay de-asserted or opening the port resets the board.
///
/// Reading is event-driven: bytes arrive on SerialPort's DataReceived thread and complete
/// lines are queued, so <see cref="ReadLine"/> can wait on "a line arrived" and an external
/// wake handle at the same time (a blocking SerialPort.ReadLine can't be interrupted).
/// </summary>
internal sealed class SerialTransport : IPadTransport
{
    private const int MaxPartial = 1024;  // drop runaway lines with no terminator

    private readonly SerialPort _port;
    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private readonly StringBuilder _partial = new();
    private readonly AutoResetEvent _lineReady = new(false);
    private volatile bool _failed;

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
        _port.DataReceived += OnDataReceived;
        _port.Open();
        Name = portName;
    }

    public string Name { get; }

    public void WriteLine(string line) => _port.Write(line + "\n");

    public string? ReadLine(int timeoutMs, WaitHandle? wake = null)
    {
        long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        WaitHandle[] handles = wake is null ? new WaitHandle[] { _lineReady } : new[] { _lineReady, wake };
        while (true)
        {
            if (TryDequeue(out string? line))
            {
                return line;
            }
            if (_failed || !_port.IsOpen)
            {
                throw new IOException($"serial port {Name} closed");
            }
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return null;
            }
            int signalled = WaitHandle.WaitAny(handles, (int)remaining);
            if (signalled == 1)
            {
                return TryDequeue(out line) ? line : null;  // woken from outside
            }
            // a line arrived (or the timeout passed): loop to collect it or give up
        }
    }

    public void DiscardInput()
    {
        _port.DiscardInBuffer();
        lock (_gate)
        {
            _lines.Clear();
            _partial.Clear();
        }
    }

    private bool TryDequeue(out string? line)
    {
        lock (_gate)
        {
            return _lines.TryDequeue(out line);
        }
    }

    private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        try
        {
            string chunk = _port.ReadExisting();
            bool any = false;
            lock (_gate)
            {
                foreach (char c in chunk)
                {
                    if (c == '\n')
                    {
                        _lines.Enqueue(_partial.ToString().TrimEnd('\r'));
                        _partial.Clear();
                        any = true;
                    }
                    else if (_partial.Length < MaxPartial)
                    {
                        _partial.Append(c);
                    }
                }
            }
            if (any)
            {
                _lineReady.Set();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _failed = true;  // port vanished; surface it from the next ReadLine
            _lineReady.Set();
        }
    }

    public void Dispose()
    {
        _port.DataReceived -= OnDataReceived;
        try
        {
            _port.Close();
        }
        catch (IOException)
        {
            // port already gone (unplugged)
        }
        _port.Dispose();
        _lineReady.Dispose();
    }
}

internal sealed class SerialTransportFactory : ITransportFactory
{
    public IPadTransport Open(string port) => new SerialTransport(port);
}
