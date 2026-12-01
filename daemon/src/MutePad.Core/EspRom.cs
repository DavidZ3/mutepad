using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MutePad.Core;

/// <summary>
/// The raw serial link the flasher drives: bytes, the DTR/RTS lines (wired to GPIO0/EN through
/// the board's auto-download circuit) and the baud rate.
/// </summary>
public interface IEspLink
{
    void Write(ReadOnlySpan<byte> data);

    /// <summary>Read up to buffer.Length bytes; 0 if nothing arrived within the timeout.</summary>
    int Read(Span<byte> buffer, int timeoutMs);

    void SetDtr(bool asserted);

    void SetRts(bool asserted);

    void SetBaud(int baud);

    void DiscardInput();

    void Delay(int ms);
}

public sealed class EspFlashException : Exception
{
    public EspFlashException(string message)
        : base(message)
    {
    }
}

/// <summary>SLIP framing used by the ESP ROM bootloader (0xC0 delimiters, 0xDB escapes).</summary>
public static class Slip
{
    public const byte End = 0xC0;
    public const byte Esc = 0xDB;
    public const byte EscEnd = 0xDC;
    public const byte EscEsc = 0xDD;

    public static byte[] Encode(ReadOnlySpan<byte> payload)
    {
        var buf = new List<byte>(payload.Length + 8) { End };
        foreach (byte b in payload)
        {
            switch (b)
            {
                case End:
                    buf.Add(Esc);
                    buf.Add(EscEnd);
                    break;
                case Esc:
                    buf.Add(Esc);
                    buf.Add(EscEsc);
                    break;
                default:
                    buf.Add(b);
                    break;
            }
        }
        buf.Add(End);
        return buf.ToArray();
    }

    /// <summary>Incremental decoder: feed bytes, collect complete frames.</summary>
    public sealed class Decoder
    {
        private readonly List<byte> _frame = new();
        private bool _inFrame;
        private bool _escape;

        /// <summary>Feed one byte; returns a frame when this byte completes one.</summary>
        public byte[]? Feed(byte b)
        {
            if (b == End)
            {
                byte[]? done = null;
                if (_inFrame && _frame.Count > 0)
                {
                    done = _frame.ToArray();
                }
                _frame.Clear();
                _inFrame = true;  // an END both closes a frame and may open the next
                _escape = false;
                return done;
            }
            if (!_inFrame)
            {
                return null;  // noise between frames (e.g. boot ROM text)
            }
            if (_escape)
            {
                _escape = false;
                _frame.Add(b switch
                {
                    EscEnd => End,
                    EscEsc => Esc,
                    _ => b,  // invalid escape: keep the byte, the command check will catch it
                });
            }
            else if (b == Esc)
            {
                _escape = true;
            }
            else
            {
                _frame.Add(b);
            }
            return null;
        }
    }
}

/// <summary>Checks on a firmware file before anything touches the board.</summary>
public static class EspImage
{
    public const int Esp32S3ChipId = 9;
    private const int PartitionTableOffset = 0x8000;

    /// <summary>
    /// A full merged image for an ESP32-S3, flashed at 0x0: bootloader header (magic 0xE9,
    /// chip ID 9) at the start and a partition table (magic AA 50) at 0x8000. An app-only
    /// .bin (which belongs at 0x10000) is rejected.
    /// </summary>
    public static void ValidateMergedEsp32S3(byte[] image)
    {
        if (image.Length < PartitionTableOffset + 32)
        {
            throw new EspFlashException($"Not a full MutePad firmware image ({image.Length} bytes is too small).");
        }
        if (image[0] != 0xE9)
        {
            throw new EspFlashException("Not an ESP firmware image (no 0xE9 header at offset 0).");
        }
        int chipId = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(12, 2));
        if (chipId != Esp32S3ChipId)
        {
            throw new EspFlashException($"Image is for chip ID {chipId}, not the ESP32-S3 ({Esp32S3ChipId}).");
        }
        if (image[PartitionTableOffset] != 0xAA || image[PartitionTableOffset + 1] != 0x50)
        {
            throw new EspFlashException("No partition table at 0x8000: use the merged mutepad-firmware image, not the app-only .bin.");
        }
    }
}

/// <summary>
/// Minimal client for the ESP32-S3 ROM serial bootloader (the esptool protocol, no stub):
/// reset into download mode, sync, check the chip, write a compressed image, verify it by MD5
/// and reset into the new firmware. The ROM is in mask ROM, so a failed or interrupted update
/// can always be retried.
/// </summary>
public sealed class EspRomFlasher
{
    // Commands
    private const byte OpSync = 0x08;
    private const byte OpSetParams = 0x0B;
    private const byte OpSpiAttach = 0x0D;
    private const byte OpChangeBaud = 0x0F;
    private const byte OpDeflBegin = 0x10;
    private const byte OpDeflData = 0x11;
    private const byte OpMd5 = 0x13;
    private const byte OpSecurityInfo = 0x14;

    private const byte ChecksumSeed = 0xEF;
    public const int BlockSize = 0x400;  // ROM loader write block
    public const int InitialBaud = 115200;
    public const int FlashSize = 16 * 1024 * 1024;

    private const int DefaultTimeoutMs = 3000;
    private const int SyncTimeoutMs = 100;
    private const int EraseMsPerMb = 40_000;
    private const int Md5MsPerMb = 8000;

    private readonly IEspLink _link;
    private readonly Slip.Decoder _decoder = new();
    private readonly Action<string> _log;

    public EspRomFlasher(IEspLink link, Action<string>? log = null)
    {
        _link = link;
        _log = log ?? (_ => { });
    }

    /// <summary>
    /// Flash a merged image at 0x0 and reboot into it. <paramref name="progress"/> gets 0..1
    /// over the data blocks. Throws <see cref="EspFlashException"/> on any failure.
    /// </summary>
    public void FlashMergedImage(byte[] image, int fastBaud = 460800, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        EspImage.ValidateMergedEsp32S3(image);

        EnterBootloader();
        int chipId = ReadChipId();
        if (chipId != EspImage.Esp32S3ChipId)
        {
            throw new EspFlashException($"Connected chip has ID {chipId}, not an ESP32-S3.");
        }
        _log("ESP32-S3 ROM bootloader connected");

        Check(OpSpiAttach, new byte[8], 0, DefaultTimeoutMs);
        SetFlashParams(FlashSize);
        if (fastBaud != InitialBaud)
        {
            ChangeBaud(fastBaud);
        }

        WriteCompressed(image, 0, progress, ct);
        VerifyMd5(image, 0);
        _log("verified");

        HardReset();
    }

    // ---------- connection ----------

    /// <summary>Classic DTR/RTS reset into download mode, then sync. Retries a few resets.</summary>
    public void EnterBootloader()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            // Same sequence as esptool's ClassicReset: EN low, GPIO0 low, release EN, release GPIO0.
            SetDtr(false);
            SetRts(true);
            _link.Delay(100);
            SetDtr(true);
            SetRts(false);
            _link.Delay(50);
            SetDtr(false);
            _link.Delay(50);  // let the ROM print its banner before we talk
            _link.DiscardInput();
            _frames.Clear();

            for (int i = 0; i < 5; i++)
            {
                if (TrySync())
                {
                    return;
                }
            }
        }
        throw new EspFlashException("The pad did not enter its bootloader (no reply to SYNC).");
    }

    private bool TrySync()
    {
        byte[] payload = new byte[36];
        payload[0] = 0x07;
        payload[1] = 0x07;
        payload[2] = 0x12;
        payload[3] = 0x20;
        payload.AsSpan(4).Fill(0x55);
        SendCommand(OpSync, payload, 0);
        if (ReadResponse(OpSync, SyncTimeoutMs) is null)
        {
            return false;
        }
        // The ROM answers one SYNC with several replies; drain them.
        while (ReadResponse(OpSync, SyncTimeoutMs) is not null)
        {
        }
        return true;
    }

    private int ReadChipId()
    {
        // flags u32, flash_crypt_cnt u8, key_purposes[7], chip_id u32, eco_version u32
        byte[] info = Check(OpSecurityInfo, Array.Empty<byte>(), 0, DefaultTimeoutMs, respDataLen: 20).Data;
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(12, 4));
    }

    private void SetFlashParams(int size)
    {
        byte[] p = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0), 0);           // flash id
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), (uint)size);  // total size
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(8), 64 * 1024);   // block
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), 4 * 1024);   // sector
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(16), 256);        // page
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(20), 0xFFFF);     // status mask
        Check(OpSetParams, p, 0, DefaultTimeoutMs);
    }

    private void ChangeBaud(int baud)
    {
        byte[] p = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0), (uint)baud);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), 0);  // ROM: second word is 0
        Check(OpChangeBaud, p, 0, DefaultTimeoutMs);
        _link.SetBaud(baud);
        _link.Delay(50);  // discard noise from the switch
        _link.DiscardInput();
        _frames.Clear();
        _log($"baud {baud}");
    }

    // ---------- writing ----------

    private void WriteCompressed(byte[] image, uint offset, IProgress<double>? progress, CancellationToken ct)
    {
        byte[] compressed = Compress(image);
        int numBlocks = (compressed.Length + BlockSize - 1) / BlockSize;
        int eraseBlocks = (image.Length + BlockSize - 1) / BlockSize;
        uint writeSize = (uint)(eraseBlocks * BlockSize);  // ROM wants the erase size rounded up
        _log($"writing {image.Length} bytes ({compressed.Length} compressed, {numBlocks} blocks)");

        byte[] begin = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(0), writeSize);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(4), (uint)numBlocks);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(8), BlockSize);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(12), offset);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(16), 0);  // not encrypted (S3 ROM takes this word)
        Check(OpDeflBegin, begin, 0, TimeoutPerMb(EraseMsPerMb, (int)writeSize));  // ROM erases up front

        for (int seq = 0; seq < numBlocks; seq++)
        {
            ct.ThrowIfCancellationRequested();
            int start = seq * BlockSize;
            int len = Math.Min(BlockSize, compressed.Length - start);
            byte[] pkt = new byte[16 + len];
            BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(0), (uint)len);
            BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(4), (uint)seq);
            compressed.AsSpan(start, len).CopyTo(pkt.AsSpan(16));
            uint checksum = Checksum(compressed.AsSpan(start, len));
            CheckWithRetry(OpDeflData, pkt, checksum, Math.Max(DefaultTimeoutMs, 5000), attempts: 3);
            progress?.Report((seq + 1) / (double)numBlocks);
        }
        // No DEFL_END: for the ROM loader it would leave the bootloader before we verify
        // (esptool skips it too); the hard reset below starts the new firmware.
    }

    private void VerifyMd5(byte[] image, uint offset)
    {
        byte[] p = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0), offset);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), (uint)image.Length);
        byte[] reply = Check(OpMd5, p, 0, TimeoutPerMb(Md5MsPerMb, image.Length), respDataLen: 32).Data;
        string actual = System.Text.Encoding.ASCII.GetString(reply).ToLowerInvariant();
        string expected = Convert.ToHexString(MD5.HashData(image)).ToLowerInvariant();
        if (actual != expected)
        {
            throw new EspFlashException($"Verification failed: flash MD5 {actual}, expected {expected}.");
        }
    }

    /// <summary>Pulse EN with GPIO0 released: boots the firmware in flash.</summary>
    public void HardReset()
    {
        SetDtr(false);
        SetRts(true);
        _link.Delay(100);
        SetRts(false);
    }

    // ---------- protocol plumbing ----------

    private readonly record struct Response(uint Value, byte[] Data);

    private bool _dtr;

    private void SetDtr(bool v)
    {
        _dtr = v;
        _link.SetDtr(v);
    }

    private void SetRts(bool v)
    {
        _link.SetRts(v);
        // Some Windows USB-serial drivers only pass an RTS change on together with a DTR
        // update, so re-send the current DTR after every RTS change (esptool does the same).
        _link.SetDtr(_dtr);
    }

    private Response Check(byte op, byte[] data, uint checksum, int timeoutMs, int respDataLen = 0)
    {
        SendCommand(op, data, checksum);
        Response? r = ReadResponse(op, timeoutMs);
        if (r is null)
        {
            throw new EspFlashException($"No reply from the pad's bootloader (command 0x{op:X2}).");
        }
        byte[] d = r.Value.Data;
        if (d.Length < respDataLen + 2)
        {
            if (d.Length >= 2 && d[0] != 0)
            {
                throw new EspFlashException($"Bootloader command 0x{op:X2} failed (error 0x{d[1]:X2}).");
            }
            throw new EspFlashException($"Short reply to bootloader command 0x{op:X2}.");
        }
        if (d[respDataLen] != 0)
        {
            throw new EspFlashException($"Bootloader command 0x{op:X2} failed (error 0x{d[respDataLen + 1]:X2}).");
        }
        return new Response(r.Value.Value, d[..respDataLen]);
    }

    private void CheckWithRetry(byte op, byte[] data, uint checksum, int timeoutMs, int attempts)
    {
        for (int left = attempts - 1; ; left--)
        {
            try
            {
                Check(op, data, checksum, timeoutMs);
                return;
            }
            catch (EspFlashException) when (left > 0)
            {
                _log($"retrying command 0x{op:X2}");
            }
        }
    }

    private void SendCommand(byte op, byte[] data, uint checksum)
    {
        byte[] pkt = new byte[8 + data.Length];
        pkt[0] = 0x00;  // request
        pkt[1] = op;
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(2), (ushort)data.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(4), checksum);
        data.CopyTo(pkt.AsSpan(8));
        _link.Write(Slip.Encode(pkt));
    }

    /// <summary>Next response to <paramref name="op"/>; other frames (stale replies) are skipped.</summary>
    private Response? ReadResponse(byte op, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        byte[] buf = new byte[256];
        while (true)
        {
            // Frames already decoded (a read can deliver several) come first.
            while (_frames.TryDequeue(out byte[]? frame))
            {
                if (frame.Length < 8 || frame[0] != 0x01 || frame[1] != op)
                {
                    continue;
                }
                int size = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(2));
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4));
                int avail = Math.Min(size, frame.Length - 8);
                return new Response(value, frame.AsSpan(8, avail).ToArray());
            }

            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return null;
            }
            int n = _link.Read(buf, (int)remaining);
            if (n == 0)
            {
                return null;
            }
            for (int i = 0; i < n; i++)
            {
                if (_decoder.Feed(buf[i]) is byte[] done)
                {
                    _frames.Enqueue(done);
                }
            }
        }
    }

    private readonly Queue<byte[]> _frames = new();

    /// <summary>ROM data checksum: XOR of all bytes, seeded with 0xEF.</summary>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        byte state = ChecksumSeed;
        foreach (byte b in data)
        {
            state ^= b;
        }
        return state;
    }

    private static byte[] Compress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            z.Write(data);
        }
        return ms.ToArray();
    }

    private static int TimeoutPerMb(int msPerMb, int size) =>
        Math.Max(DefaultTimeoutMs, (int)((long)msPerMb * size / 1_000_000));
}
