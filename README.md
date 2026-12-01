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

## Protocol

Line-based ASCII over the board's CH343 USB-serial at 115200 baud.

| Direction | Line | Meaning |
|---|---|---|
| host → board | `HELLO` | handshake request |
| board → host | `MUTEPAD v1` | handshake reply |
| host → board | `S1` / `S0` | muted / live (on change and every ~1 s) |
| board → host | `T` | toggle request (one per tap) |
