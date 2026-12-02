# Developing MutePad

How the repository is laid out, how to build and test each part, and how releases are made.
For what MutePad is and how to install it, see the [README](../README.md).

## Repository

| Path | What |
|---|---|
| `firmware/` | ESP-IDF v5.2 + LVGL 8.3 firmware |
| `firmware/components/padcore/` | Protocol parser, pad state logic and the animated scenes in plain C, unit-tested on the PC |
| `daemon/src/MutePad.Core/` | Protocol, session, reconnect, level meter and ROM bootloader client; no Windows APIs |
| `daemon/src/MutePad/` | The tray app: Core Audio (NAudio), serial, WMI port lookup |
| `daemon/installer/` | Per-user MSI (WiX 5) |
| `docs/protocol.md` | The serial protocol, v1 (MutePad 1.0), v2 (2.0), v3 (3.0) and v4 (3.1) |

## Firmware

```powershell
cd firmware
idf.py build flash          # ESP-IDF v5.2
./test/host/run.ps1         # padcore unit tests (gcc)
```

`firmware/tools/fake_host.py` stands in for the tray app to test a pad over serial, and
`firmware/tools/v3_probe.py` stress-tests the v3 lines.

### Flashing without the tray app

Each release has `mutepad-firmware-<version>.bin`, a full image for offset 0x0:

```powershell
python -m esptool --chip esp32s3 -p COM7 write_flash 0x0 mutepad-firmware-<version>.bin
```

## Tray app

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
[protocol.md](protocol.md). Any tray app version works with any pad firmware version (1.0, 2.0,
3.0 or 3.1); the pair uses the lower protocol version, so the newest features need both sides on
the same release. Peak hold is worked out on the pad, so it only needs 3.0 firmware.

## CI and releases

GitHub Actions ([.github/workflows/ci.yml](../.github/workflows/ci.yml)) runs on every push and
PR: padcore tests (gcc on Linux), the firmware build (ESP-IDF v5.2 container), and the tray app's
tests, build and MSI (Windows, with the firmware bundled in).

To release, push a tag:

```powershell
git tag -a v3.1.0 -m "MutePad 3.1.0"
git push origin v3.1.0
```

CI builds everything as `3.1.0` and creates a **draft** release with `MutePad-3.1.0.msi`,
`MutePad.exe`, `mutepad-firmware-3.1.0.bin` and `SHA256SUMS.txt`. Write the notes, then publish.
