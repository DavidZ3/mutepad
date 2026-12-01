using System.Buffers.Binary;
using MutePad.Core;

namespace MutePad.Core.Tests;

public class EspRomFlasherTests
{
    /// <summary>A plausible merged image: bootloader header, partition table at 0x8000, mixed content.</summary>
    internal static byte[] MakeImage(int size = 0x30000, int chipId = 9)
    {
        var rng = new Random(1234);
        byte[] img = new byte[size];
        img.AsSpan().Fill(0xFF);
        img[0] = 0xE9;
        BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(12, 2), (ushort)chipId);
        img[0x8000] = 0xAA;
        img[0x8001] = 0x50;
        // app-like region: half random (incompressible), half repetitive, with SLIP special bytes
        rng.NextBytes(img.AsSpan(0x10000, 0x8000));
        for (int i = 0x18000; i < size; i++)
        {
            img[i] = (byte)(i % 7 == 0 ? 0xC0 : i % 5 == 0 ? 0xDB : i & 0x3F);
        }
        return img;
    }

    [Theory]
    [InlineData(4)]  // ESP32-S3 ROM: 2 status + 2 reserved bytes
    [InlineData(2)]  // stub-style replies
    public void Flashes_verifies_and_boots_the_new_image(int statusLength)
    {
        var rom = new FakeEspRom { StatusLength = statusLength };
        byte[] image = MakeImage();
        var progress = new List<double>();

        new EspRomFlasher(rom).FlashMergedImage(image, progress: new SyncProgress(progress.Add));

        Assert.Equal(image, rom.Flash.AsSpan(0, image.Length).ToArray());
        Assert.True(rom.BootedApp);
        Assert.False(rom.InDownloadMode);
        Assert.Equal(460800, rom.RomBaud);
        Assert.Equal(EspRomFlasher.FlashSize, rom.SetParamsSize);
        Assert.Equal(1.0, progress.Last());
        Assert.True(progress.SequenceEqual(progress.Order()));  // monotonic
        Assert.Contains((byte)0x13, rom.Ops);                  // verified by MD5
    }

    [Fact]
    public void Keeps_the_initial_baud_when_asked()
    {
        var rom = new FakeEspRom();
        new EspRomFlasher(rom).FlashMergedImage(MakeImage(), fastBaud: EspRomFlasher.InitialBaud);
        Assert.Equal(EspRomFlasher.InitialBaud, rom.RomBaud);
        Assert.DoesNotContain((byte)0x0F, rom.Ops);
        Assert.True(rom.BootedApp);
    }

    [Fact]
    public void Retries_a_data_block_lost_on_the_wire()
    {
        var rom = new FakeEspRom { DropRequestForSeqOnce = 3 };
        byte[] image = MakeImage();
        new EspRomFlasher(rom).FlashMergedImage(image);
        Assert.Equal(image, rom.Flash.AsSpan(0, image.Length).ToArray());
    }

    [Fact]
    public void Corrupted_write_fails_verification_and_does_not_boot()
    {
        var rom = new FakeEspRom { CorruptBlockSeq = 5 };
        var ex = Assert.Throws<EspFlashException>(() => new EspRomFlasher(rom).FlashMergedImage(MakeImage()));
        Assert.Contains("Verification failed", ex.Message);
        Assert.False(rom.BootedApp);  // stays in the ROM loader, ready for a retry
    }

    [Fact]
    public void Wrong_chip_is_refused_before_writing()
    {
        var rom = new FakeEspRom { ChipId = 5 };  // e.g. an ESP32-C3
        var ex = Assert.Throws<EspFlashException>(() => new EspRomFlasher(rom).FlashMergedImage(MakeImage()));
        Assert.Contains("not an ESP32-S3", ex.Message);
        Assert.DoesNotContain((byte)0x10, rom.Ops);
    }

    [Fact]
    public void Board_that_never_enters_download_mode_gives_a_clear_error()
    {
        var rom = new FakeEspRom { NeverBoots = true };
        var ex = Assert.Throws<EspFlashException>(() => new EspRomFlasher(rom).FlashMergedImage(MakeImage()));
        Assert.Contains("bootloader", ex.Message);
    }

    [Fact]
    public void Enters_download_mode_with_the_auto_download_reset()
    {
        var rom = new FakeEspRom();
        new EspRomFlasher(rom).EnterBootloader();
        Assert.True(rom.InDownloadMode);
        Assert.Equal(1, rom.DownloadModeEntries);
    }

    [Theory]
    [InlineData("magic")]
    [InlineData("chip")]
    [InlineData("app-only")]
    [InlineData("tiny")]
    public void Bad_images_are_rejected_before_touching_the_board(string problem)
    {
        byte[] image = MakeImage();
        switch (problem)
        {
            case "magic":
                image[0] = 0x00;
                break;
            case "chip":
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(12, 2), 0);  // ESP32
                break;
            case "app-only":
                image[0x8000] = 0xFF;
                break;
            case "tiny":
                image = image[..0x100];
                break;
        }
        var rom = new FakeEspRom();
        Assert.Throws<EspFlashException>(() => new EspRomFlasher(rom).FlashMergedImage(image));
        Assert.Equal(0, rom.LineChanges);  // the board was never reset
    }

    [Fact]
    public void Cancellation_stops_between_blocks()
    {
        var rom = new FakeEspRom();
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p > 0.3)
            {
                cts.Cancel();
            }
        });
        Assert.Throws<OperationCanceledException>(() =>
            new EspRomFlasher(rom).FlashMergedImage(MakeImage(), progress: progress, ct: cts.Token));
        Assert.False(rom.BootedApp);
    }

    /// <summary>IProgress that reports synchronously (Progress&lt;T&gt; posts to a context).</summary>
    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _report;

        public SyncProgress(Action<double> report) => _report = report;

        public void Report(double value) => _report(value);
    }
}

public class SlipTests
{
    [Fact]
    public void Round_trips_special_bytes()
    {
        byte[] payload = { 0x01, 0xC0, 0x02, 0xDB, 0xC0, 0xDB, 0xDC, 0xDD, 0x00 };
        byte[] encoded = Slip.Encode(payload);
        Assert.Equal(Slip.End, encoded[0]);
        Assert.Equal(Slip.End, encoded[^1]);
        Assert.DoesNotContain(Slip.End, encoded[1..^1]);

        var dec = new Slip.Decoder();
        byte[]? frame = null;
        foreach (byte b in encoded)
        {
            frame = dec.Feed(b) ?? frame;
        }
        Assert.Equal(payload, frame);
    }

    [Fact]
    public void Ignores_noise_between_frames_and_handles_back_to_back_frames()
    {
        var dec = new Slip.Decoder();
        var frames = new List<byte[]>();
        byte[] stream = System.Text.Encoding.ASCII.GetBytes("ESP-ROM boot text\r\n")
            .Concat(Slip.Encode(new byte[] { 1, 2, 3 }))
            .Concat(Slip.Encode(new byte[] { 4, 5 }))
            .ToArray();
        foreach (byte b in stream)
        {
            if (dec.Feed(b) is byte[] f)
            {
                frames.Add(f);
            }
        }
        Assert.Equal(2, frames.Count);
        Assert.Equal(new byte[] { 1, 2, 3 }, frames[0]);
        Assert.Equal(new byte[] { 4, 5 }, frames[1]);
    }

    [Fact]
    public void Checksum_matches_the_rom_definition()
    {
        Assert.Equal(0xEFu, EspRomFlasher.Checksum(ReadOnlySpan<byte>.Empty));
        Assert.Equal((uint)(0xEF ^ 0x01 ^ 0xFF), EspRomFlasher.Checksum(new byte[] { 0x01, 0xFF }));
    }
}
