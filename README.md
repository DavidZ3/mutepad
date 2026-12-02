# MutePad

A desk mute button and always-correct mute indicator for a Windows PC. A Waveshare
ESP32-S3-Touch-LCD-1.28 (a 1.28" round touchscreen) is the button and the display; a small tray
app owns the real Windows mute state.

- **Tap to mute.** Tap the pad to mute or unmute your mic in Windows, so it works with every app.
  Or switch to **hold to talk** (push-to-talk) in the tray.
- **Never wrong.** The pad shows what Windows reports, including mutes from Teams, Zoom or the
  taskbar, within milliseconds. If the PC goes away it shows NO HOST; if the chosen mic is
  unplugged it shows NO MIC and names it.
- **Live level ring** around the edge while you're live, so you can see you're being heard, with
  a **peak hold** tick that marks your last peak for a second, then falls back.
- **Clip indicator:** a CLIP warning and a yellow level ring when your mic clips, held for 1.5 s.
  It works at any Windows mic level, and it learns mics that clip below digital full scale.
- **Themes:** Classic, Colour-blind safe (blue/orange), High contrast, Midnight, Snow Miku and
  Kawaii Miku.
- **Kawaii Miku:** an animated pixel-art Miku in a Santa hat replaces the mic icon. She dances to
  your voice while you're live and goes "shh" while you're muted, with snow falling. Needs pad
  firmware 3.1.
- **Orientation:** rotate the pad's screen in 90° steps, for mounting it on its side or upside
  down.
- **Tap feedback:** a flash on every touch, and a spinner if the PC hasn't answered yet.
- **Tray settings:** which mic to control, press mode, brightness (10 % steps), theme,
  orientation, start with Windows.
- **Update the pad from the tray.** The app bundles matching firmware and flashes it over USB.

## Install

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64).
2. Download `MutePad-<version>.msi` from [Releases](https://github.com/DavidZ3/mutepad/releases)
   and run it. It installs for your user only (no admin rights), adds a Start Menu shortcut,
   starts MutePad, and starts it with Windows.
3. Plug in the pad. Right-click the tray dot:
   - **Microphone**: pick the mic to control (default: the Windows default communications mic).
   - **Update pad firmware**: install the firmware bundled with this version. A new pad, or one
     on older firmware, needs this once.

Tray dot colours: red muted, green live, grey pad not found, orange no microphone.
Settings and a diagnostic log are in `%LOCALAPPDATA%\MutePad\`.

To flash a pad without the tray app, use the release's `mutepad-firmware-<version>.bin` (a full
image for offset 0x0): `python -m esptool --chip esp32s3 -p COM7 write_flash 0x0 mutepad-firmware-<version>.bin`.

## Hardware

Waveshare ESP32-S3-Touch-LCD-1.28: ESP32-S3R2 (2 MB quad PSRAM, unused), 16 MB flash,
GC9A01 240x240 round display (SPI), CST816S touch (I2C), CH343P USB-serial. Powered and
connected over USB-C.

## Repository

| Path | What |
|---|---|
| `firmware/` | ESP-IDF v5.2 + LVGL 8.3 firmware |
| `firmware/components/padcore/` | Protocol parser and pad state logic in plain C, unit-tested on the PC |
| `daemon/src/MutePad.Core/` | Protocol, session, reconnect, level meter and ROM bootloader client; no Windows APIs |
| `daemon/src/MutePad/` | The tray app: Core Audio (NAudio), serial, WMI port lookup |
| `daemon/installer/` | Per-user MSI (WiX 5) |
| `docs/protocol.md` | The serial protocol, v1 (MutePad 1.0), v2 (2.0), v3 (3.0) and v4 (3.1) |

### Firmware

```powershell
cd firmware
idf.py build flash          # ESP-IDF v5.2
./test/host/run.ps1         # padcore unit tests (gcc)
```

`firmware/tools/fake_host.py` stands in for the tray app to test a pad over serial, and
`firmware/tools/v3_probe.py` stress-tests the v3 lines.

### Tray app

```powershell
cd daemon
dotnet test tests/MutePad.Core.Tests
dotnet publish src/MutePad -c Release -o publish
dotnet tool restore
dotnet wix extension add -g WixToolset.Util.wixext/5.0.2
dotnet wix build installer/MutePad.wxs -ext WixToolset.Util.wixext -arch x64 -d Version=3.1.0 -d ExePath=publish/MutePad.exe -o publish/MutePad.msi
```

A local build bundles pad firmware only if `daemon/src/MutePad/firmware/mutepad-firmware.bin`
exists (CI puts it there).

## Protocol

Line-based ASCII over the CH343 USB-serial at 115200 baud, readable in any serial terminal. See
[docs/protocol.md](docs/protocol.md). Any tray app version works with any pad firmware version
(1.0, 2.0, 3.0 or 3.1); the pair uses the lower protocol version, so the newest features need both
sides on the same release. Peak hold is worked out on the pad, so it only needs 3.0 firmware.

## CI and releases

GitHub Actions ([.github/workflows/ci.yml](.github/workflows/ci.yml)) runs on every push and PR:
padcore tests (gcc on Linux), the firmware build (ESP-IDF v5.2 container), and the tray app's
tests, build and MSI (Windows, with the firmware bundled in).

To release, push a tag:

```powershell
git tag -a v3.1.0 -m "MutePad 3.1.0"
git push origin v3.1.0
```

CI builds everything as `3.1.0` and creates a **draft** release with `MutePad-3.1.0.msi`,
`MutePad.exe`, `mutepad-firmware-3.1.0.bin` and `SHA256SUMS.txt`. Write the notes, then publish.

## Credits

Hatsune Miku is a character of Crypton Future Media, INC. The Kawaii Miku scene is original,
non-commercial fan art drawn for this project under the
[Piapro Character License](https://piapro.net/intl/en_for_creators.html).
