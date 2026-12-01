using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MutePad.Core;

namespace MutePad.Core.Tests;

/// <summary>
/// Simulated ESP32-S3 ROM bootloader on the far end of an <see cref="IEspLink"/>. It enters
/// download mode only on the auto-download reset sequence, validates every request the way the
/// ROM does, keeps a simulated flash, and can be told to misbehave.
/// </summary>
internal sealed class FakeEspRom : IEspLink
{
    private readonly Slip.Decoder _decoder = new();
    private readonly Queue<byte> _out = new();
    private bool _dtr;
    private bool _rts;
    private int _hostBaud = EspRomFlasher.InitialBaud;
    private int _romBaud = EspRomFlasher.InitialBaud;

    // DEFL state
    private uint _deflOffset;
    private int _deflBlocks;
    private int _nextSeq;
    private readonly MemoryStream _compressed = new();

    public byte[] Flash { get; } = Enumerable.Repeat((byte)0xFF, 2 * 1024 * 1024).ToArray();

    // Behaviour knobs
    public int StatusLength { get; set; } = 4;           // the S3 ROM sends 2 status + 2 reserved bytes
    public uint ChipId { get; set; } = 9;
    public bool NeverBoots { get; set; }
    public int? CorruptBlockSeq { get; set; }           // store this block with a flipped byte
    public int? DropRequestForSeqOnce { get; set; }     // swallow this data block once (lost on the wire)

    // Observations
    public bool InDownloadMode { get; private set; }
    public int DownloadModeEntries { get; private set; }
    public bool BootedApp { get; private set; }
    public int LineChanges { get; private set; }
    public List<byte> Ops { get; } = new();
    public int? SetParamsSize { get; private set; }
    public bool Attached { get; private set; }
    public int BlocksWritten { get; private set; }

    public int RomBaud => _romBaud;

    // ---------- IEspLink ----------

    public void SetDtr(bool asserted)
    {
        _dtr = asserted;
        LineChanges++;
    }

    public void SetRts(bool asserted)
    {
        bool releasingEn = _rts && !asserted;
        _rts = asserted;
        LineChanges++;
        if (asserted)
        {
            InDownloadMode = false;  // EN low: chip held in reset
            BootedApp = false;
        }
        else if (releasingEn)
        {
            // Out of reset: GPIO0 (DTR) low selects download mode, high boots the app.
            if (_dtr && !NeverBoots)
            {
                InDownloadMode = true;
                DownloadModeEntries++;
                _romBaud = EspRomFlasher.InitialBaud;
                Emit(Encoding.ASCII.GetBytes("ESP-ROM:esp32s3-20210327\r\nwaiting for download\r\n"));
            }
            else if (!_dtr)
            {
                BootedApp = true;
            }
        }
    }

    public void SetBaud(int baud) => _hostBaud = baud;

    public void DiscardInput() => _out.Clear();

    public void Delay(int ms)
    {
    }

    public int Read(Span<byte> buffer, int timeoutMs)
    {
        int n = 0;
        while (n < buffer.Length && _out.Count > 0)
        {
            buffer[n++] = _out.Dequeue();
        }
        return n;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (!InDownloadMode || _hostBaud != _romBaud)
        {
            return;  // app running, or baud mismatch: the ROM sees garbage
        }
        foreach (byte b in data)
        {
            if (_decoder.Feed(b) is byte[] frame)
            {
                Handle(frame);
            }
        }
    }

    // ---------- ROM behaviour ----------

    private void Handle(byte[] f)
    {
        if (f.Length < 8 || f[0] != 0x00)
        {
            return;
        }
        byte op = f[1];
        int size = BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(2));
        uint chk = BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(4));
        byte[] data = f.AsSpan(8).ToArray();
        if (data.Length != size)
        {
            Reply(op, 0, Array.Empty<byte>(), error: 0x07);
            return;
        }
        Ops.Add(op);

        switch (op)
        {
            case 0x08:  // SYNC
                if (data.Length == 36 && data[0] == 0x07 && data[1] == 0x07 && data[2] == 0x12 && data[3] == 0x20
                    && data.Skip(4).All(b => b == 0x55))
                {
                    for (int i = 0; i < 8; i++)
                    {
                        Reply(op, 0x12345678, Array.Empty<byte>());
                    }
                }
                break;

            case 0x14:  // GET_SECURITY_INFO
            {
                byte[] info = new byte[20];
                BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(12), ChipId);
                Reply(op, 0, info);
                break;
            }

            case 0x0D:  // SPI_ATTACH
                Attached = data.Length == 8;
                Reply(op, 0, Array.Empty<byte>(), error: Attached ? null : (byte)0x07);
                break;

            case 0x0B:  // SPI_SET_PARAMS
                SetParamsSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
                Reply(op, 0, Array.Empty<byte>());
                break;

            case 0x0F:  // CHANGE_BAUDRATE: reply at the old rate, then switch
                Reply(op, 0, Array.Empty<byte>());
                _romBaud = (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
                break;

            case 0x10:  // FLASH_DEFL_BEGIN
            {
                if (!Attached || data.Length != 20)
                {
                    Reply(op, 0, Array.Empty<byte>(), error: 0x07);
                    break;
                }
                uint writeSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0));
                _deflBlocks = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
                int blockSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
                _deflOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
                if (blockSize != EspRomFlasher.BlockSize || writeSize % EspRomFlasher.BlockSize != 0)
                {
                    Reply(op, 0, Array.Empty<byte>(), error: 0x07);
                    break;
                }
                Flash.AsSpan((int)_deflOffset, (int)writeSize).Fill(0xFF);  // erase up front
                _nextSeq = 0;
                _compressed.SetLength(0);
                Reply(op, 0, Array.Empty<byte>());
                break;
            }

            case 0x11:  // FLASH_DEFL_DATA
            {
                int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0));
                int seq = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
                if (DropRequestForSeqOnce == seq)
                {
                    DropRequestForSeqOnce = null;
                    return;  // lost: no reply, host must retry
                }
                byte[] block = data.AsSpan(16).ToArray();
                if (len != block.Length || seq != _nextSeq || chk != RomChecksum(block))
                {
                    Reply(op, 0, Array.Empty<byte>(), error: 0x07);
                    break;
                }
                if (CorruptBlockSeq == seq)
                {
                    block[^1] ^= 0x5A;
                }
                _compressed.Write(block);
                _nextSeq++;
                BlocksWritten++;
                if (_nextSeq == _deflBlocks)
                {
                    InflateIntoFlash();
                }
                Reply(op, 0, Array.Empty<byte>());
                break;
            }

            case 0x13:  // SPI_FLASH_MD5
            {
                int addr = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0));
                int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
                string hex = Convert.ToHexString(MD5.HashData(Flash.AsSpan(addr, len))).ToLowerInvariant();
                Reply(op, 0, Encoding.ASCII.GetBytes(hex));
                break;
            }

            default:
                Reply(op, 0, Array.Empty<byte>(), error: 0x05);  // unknown command
                break;
        }
    }

    /// <summary>The ROM's own definition, kept separate from the flasher's so a bug can't agree with itself.</summary>
    private static uint RomChecksum(byte[] block)
    {
        int state = 0xEF;
        for (int i = 0; i < block.Length; i++)
        {
            state ^= block[i];
        }
        return (uint)state;
    }

    private void InflateIntoFlash()
    {
        try
        {
            _compressed.Position = 0;
            using var z = new ZLibStream(_compressed, CompressionMode.Decompress, leaveOpen: true);
            using var plain = new MemoryStream();
            z.CopyTo(plain);
            plain.ToArray().CopyTo(Flash, (int)_deflOffset);
        }
        catch (InvalidDataException)
        {
            // corrupted stream: flash keeps whatever was erased; MD5 will disagree
        }
    }

    private void Reply(byte op, uint value, byte[] respData, byte? error = null)
    {
        byte[] status = new byte[StatusLength];
        if (error is byte e)
        {
            status[0] = 1;
            status[1] = e;
        }
        byte[] body = respData.Concat(status).ToArray();
        byte[] pkt = new byte[8 + body.Length];
        pkt[0] = 0x01;
        pkt[1] = op;
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(2), (ushort)body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(4), value);
        body.CopyTo(pkt.AsSpan(8));
        Emit(Slip.Encode(pkt));
    }

    private void Emit(byte[] bytes)
    {
        foreach (byte b in bytes)
        {
            _out.Enqueue(b);
        }
    }
}
