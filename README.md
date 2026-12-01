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

Troubleshooting: if the pad lights up but shows NO HOST and no COM port appears, flip the
USB-C plug at the board. In one orientation it gets power but no USB data.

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
  communications mic. A chosen mic that is unplugged shows as NO HOST and is never swapped for another.
- **Start with Windows**: adds or removes a per-user Run entry for the exe's current location.

Tray dot colours: red muted, green live, grey pad not found, orange no microphone.
Settings and a diagnostic log are in `%LOCALAPPDATA%\MutePad\`.

## Protocol

Line-based ASCII over the board's CH343 USB-serial at 115200 baud.

| Direction | Line | Meaning |
|---|---|---|
| host → board | `HELLO` | handshake request |
| board → host | `MUTEPAD v1` | handshake reply |
| host → board | `S1` / `S0` | muted / live (on change and every ~1 s) |
| board → host | `T` | toggle request (one per tap) |
