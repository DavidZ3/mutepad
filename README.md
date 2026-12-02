<div align="center">

# MutePad

**A desk mute button that's never wrong.**

[![CI](https://github.com/DavidZ3/mutepad/actions/workflows/ci.yml/badge.svg)](https://github.com/DavidZ3/mutepad/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/DavidZ3/mutepad)](https://github.com/DavidZ3/mutepad/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D6)

<!-- demo video: paste the github.com/user-attachments/assets/... URL on its own line here -->

</div>

MutePad turns a 1.28" round touchscreen into a mute button for your Windows PC. Tap it to mute
or unmute your mic in every app at once. A small tray app keeps it in step with the real Windows
mute state, so the pad always shows the truth, even when something else changed it.

<table align="center">
  <tr>
    <td align="center"><img src="docs/media/theme-colour-blind-live.jpg" width="220" alt="Pad showing LIVE in blue with the level ring"><br><sub><b>Live</b>, with the level ring<br>(Colour-blind safe theme)</sub></td>
    <td align="center"><img src="docs/media/theme-midnight-muted.jpg" width="220" alt="Pad showing MUTED in red on a dark background"><br><sub><b>Muted</b><br>(Midnight theme)</sub></td>
    <td align="center"><img src="docs/media/theme-snow-miku.jpg" width="220" alt="Pixel-art Miku in a Santa hat dancing on the pad"><br><sub><b>Snow Miku</b>, dancing to your voice<br>(animated theme)</sub></td>
  </tr>
</table>

## Features

**On the pad**

- **Tap to mute**, or switch to hold to talk.
- **Always right.** It shows what Windows reports within milliseconds; NO HOST if the PC goes
  away, NO MIC (with its name) if your mic is unplugged.
- **Live level ring** while you're live, with a peak-hold tick.
- **Clip warning** that learns where your mic really clips, at any Windows mic level.
- **Five themes:** Classic, Colour-blind safe, High contrast, Midnight and Snow Miku, a pixel-art
  Miku who dances while you talk and goes "shh" while you're muted.
- **Any orientation:** rotate the screen in 90° steps for mounting it sideways or upside down.
- **Tap feedback:** a flash on every touch, and a spinner if the PC hasn't answered yet.

**In the tray**

- Pick the mic, press mode, brightness, theme and orientation.
- Installs for your user only (no admin rights) and starts with Windows.
- Updates the pad's firmware over USB with one click.

## How it works

```mermaid
%%{init: {"sequence": {"mirrorActors": false}}}%%
sequenceDiagram
    participant Pad as The pad
    participant Tray as MutePad tray app
    participant Win as Windows mic
    participant Other as Sound settings etc.

    Note over Pad,Win: You tap the pad
    Pad->>Tray: tap (a request)
    Tray->>Win: mute
    Win-->>Tray: reads back: muted
    Tray->>Pad: MUTED

    Note over Pad,Other: Something else unmutes the mic
    Other->>Win: unmute
    Win-->>Tray: mute changed
    Tray->>Pad: LIVE

    Note over Pad,Win: While you're live
    Win-->>Tray: mic level
    Tray->>Pad: level, 20 times a second

    Note over Pad,Win: Always
    Tray->>Pad: state again, every second
    Note over Pad,Win: No state for 3 s: the pad shows NO HOST
```

Windows is the only source of truth. A tap on the pad is only a request: the tray app mutes or
unmutes the Windows mic, reads the result back, and sends the pad that. Anything else that mutes
the Windows mic (Sound settings, a headset mute button that reports to Windows, another app that
mutes the device) reaches the pad within milliseconds.

Mute buttons inside apps such as Teams or Zoom only silence that app, not the Windows mic, so the
pad doesn't see them. Mute with the pad instead and every app goes quiet at once.

## What you need

- A [Waveshare ESP32-S3-Touch-LCD-1.28](https://www.waveshare.com/esp32-s3-touch-lcd-1.28.htm)
  (no soldering).
- A USB-C cable.
- A Windows PC with the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64).

## Install

1. Download `MutePad-<version>.msi` from [Releases](https://github.com/DavidZ3/mutepad/releases/latest)
   and run it. It adds a Start Menu shortcut and starts MutePad.
2. Plug in the pad.
3. Right-click the tray dot, then **Update pad firmware**, then **Install bundled firmware**. A new
   pad, or one on older firmware, needs this once.
4. In the same menu, pick your **Microphone** (the default is the Windows default communications
   mic) and a **Pad theme**.

Tray dot colours: red muted, green live, grey pad not found, orange no microphone. Settings and a
diagnostic log are in `%LOCALAPPDATA%\MutePad\`.

## Build from source

The firmware (ESP-IDF and LVGL), the tray app (.NET 8), the serial protocol and the release process
are covered in [docs/development.md](docs/development.md) and [docs/protocol.md](docs/protocol.md).

## License

The code is under the [MIT License](LICENSE). The Snow Miku artwork is not: see Credits.

## Credits

Hatsune Miku and Snow Miku are characters of Crypton Future Media, INC. The Snow Miku theme's
artwork is original, non-commercial fan art drawn for this project (not an official Snow Miku
design) under the [Piapro Character License](https://piapro.net/intl/en_for_creators.html).
