# mutepad

A desk mute button for a USB mic. A Waveshare ESP32-S3-Touch-LCD-1.28 acts as the button and the indicator, and a Windows tray daemon owns the actual mute state.

- Tap the screen and the daemon toggles mute on the Windows capture device.
- The screen always shows the real OS mute state, even when you mute from Zoom, Teams or the taskbar.
- If the host goes quiet for about 3 s, the screen shows NO HOST so it never shows a misleading colour.

## Layout

- `firmware/`: ESP-IDF + LVGL firmware for the board
- `daemon/`: C# / .NET 8 tray app (NAudio for Core Audio, System.IO.Ports for serial)

## Hardware

Waveshare ESP32-S3-Touch-LCD-1.28: ESP32-S3R2, 1.28" round 240x240 GC9A01 (SPI), CST816S touch (I2C), CH343P USB-serial.
Build with ESP-IDF v5.2: `idf.py build flash` from `firmware/`.

Screens: LIVE (dim green), MUTED (bright red, mic with slash), NO HOST (amber).

Tests for the protocol and state logic run on the PC: `firmware/test/host/run.ps1` (needs gcc).
`firmware/tools/fake_host.py` stands in for the daemon to test the board over serial.

## Daemon

A tray app (needs the .NET 8 Desktop Runtime). It finds the board by its CH343 USB ID, confirms
it with the `HELLO` handshake, pushes the mute state, and reconnects after unplugging or sleep.

```powershell
cd daemon
dotnet test tests/MutePad.Core.Tests
dotnet publish src/MutePad -c Release -o publish
```

Copy `publish\MutePad.exe` somewhere permanent (for example `%LOCALAPPDATA%\Programs\MutePad`) and run it.
Then right-click the tray dot:

- **Microphone**: pick the capture device to control. The default is the Windows default
  communications mic. A chosen mic that is unplugged shows as NO MIC on the pad (NO HOST with
  1.0 firmware) and is never swapped for another.
- **Start with Windows**: adds or removes a per-user Run entry for the exe's current location.

Tray dot colours: red muted, green live, grey pad not found, orange no microphone.
Settings and a diagnostic log are in `%LOCALAPPDATA%\MutePad\`.

## Protocol

Line-based ASCII over the board's CH343 USB-serial at 115200 baud, readable in any serial
terminal. See [docs/protocol.md](docs/protocol.md) for v1 (MutePad 1.0) and v2 (2.0), and how
each version stays compatible with the other.

## CI and releases

GitHub Actions ([.github/workflows/ci.yml](.github/workflows/ci.yml)) runs on every push and PR:
the firmware logic tests (gcc), the firmware build (ESP-IDF v5.2 container), and the daemon build
and tests (Windows). The firmware image and daemon exe are kept as run artifacts.

To release, push a tag:

```powershell
git tag -a v2.0.0 -m "MutePad 2.0.0"
git push origin v2.0.0
```

CI builds both with version `2.0.0` and creates a **draft** release with `MutePad.exe`,
`mutepad-firmware-2.0.0.bin` and `SHA256SUMS.txt`. Write the notes, then publish it.
