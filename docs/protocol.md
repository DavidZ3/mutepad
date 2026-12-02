# MutePad serial protocol

The pad and the PC daemon talk over the board's CH343 USB-serial port at **115200 baud, 8N1**.
Every message is one line of printable ASCII ending in `\n`. A trailing `\r` is ignored, so
the protocol can be typed by hand in any serial terminal.

Two rules hold in every version:

1. **The host owns the mute state.** The pad shows what the host last reported and sends
   *requests* (taps, presses). It never changes the mute state itself.
2. **Unknown lines are ignored** by both sides. This is what lets a newer side add messages
   without breaking an older one.

Version 1 shipped in MutePad 1.0, version 2 in MutePad 2.0, version 3 in MutePad 3.0 and
version 4 in MutePad 3.1.

---

## Version 1 (MutePad 1.0)

| Direction | Line | Meaning |
|---|---|---|
| host → pad | `HELLO` | Handshake request. |
| pad → host | `MUTEPAD v1` | Handshake reply. |
| host → pad | `S1` | Mic is muted. |
| host → pad | `S0` | Mic is live. |
| pad → host | `T` | Tap: please toggle mute. |

**Handshake.** The host discards any buffered input, sends `HELLO`, and waits up to 1.5 s for
exactly `MUTEPAD v1` (after trimming whitespace). Other lines in between, such as the ESP32 ROM
banner, are ignored.

**State and heartbeat.** The host sends `S0`/`S1` right after the handshake, immediately when
the mute state changes (including straight after handling a `T`), and at least every 1 s.
If the pad hears no `S` line for **3 s** it shows NO HOST, and it ignores taps until the next `S`.
Without a usable microphone the host sends nothing, so the pad falls back to NO HOST.

**Taps.** The pad sends one `T` per tap and drops taps within 300 ms of the last accepted one.

**Limits.** The pad drops (and ignores) any line longer than 31 characters.

**Reset.** DTR and RTS are wired to the ESP32's EN and GPIO0. The host keeps both de-asserted;
asserting them resets the board or puts it into its ROM bootloader.

---

## Version 2 (MutePad 2.0)

Version 2 adds messages for the firmware version, the controlled mic's name, a "no mic" state,
the live input level, press/release (for push-to-talk), and brightness. Everything in version 1
still works unchanged.

### Compatibility

| Host | Pad | Result |
|---|---|---|
| v2 | v2 | Full v2. |
| v2 | v1 | v2 host falls back to v1 (about 0.5 s slower to connect). Nothing v2-only is sent. |
| v1 | v2 | v2 pad answers the v1 handshake and behaves exactly like a v1 pad. |

The pad decides how to behave from the handshake it last received, and starts in v1 behaviour
after it boots.

### Handshake

The host sends `HELLO <n>`, where `<n>` is the highest protocol version it supports. The pad
replies with the **lower** of `<n>` and its own version. A bare `HELLO` means version 1.

| Host sends | v1 pad replies | v2 pad replies |
|---|---|---|
| `HELLO` | `MUTEPAD v1` | `MUTEPAD v1` |
| `HELLO 2` | *(nothing: unknown line)* | `MUTEPAD v2 fw=2.0.0 board=ws-s3-lcd-1.28` |
| `HELLO 3` (future host) | *(nothing)* | `MUTEPAD v2 fw=2.0.0 board=ws-s3-lcd-1.28` |

**Host procedure.** Discard input, send `HELLO 2`, and wait up to 0.5 s for a line starting
with `MUTEPAD v`. If none arrives, send `HELLO` and wait up to 1.5 s as in version 1.

**Reply format.** `MUTEPAD v<version>` followed by space-separated `key=value` fields. Hosts must
ignore keys they don't know. Defined keys:

| Key | Example | Meaning |
|---|---|---|
| `fw` | `2.0.0` | Firmware version (semver). The tray shows it, and the pad updater uses it. |
| `board` | `ws-s3-lcd-1.28` | Board ID, so the updater only flashes a matching firmware image. |

**After a v2 handshake** the host sends, in this order: the `B` brightness lines, `N` (mic name),
and `S` (state). Then it streams `L` (level) and keeps the 1 s `S` heartbeat.

### Pad reboot detection

When it boots, a v2 pad sends one unsolicited line:

```
MUTEPAD boot fw=2.0.0 board=ws-s3-lcd-1.28
```

A v2 host that sees this line outside a handshake runs the handshake again and resends `B`, `N`
and `S`. Without it, a pad that reset on its own would fall back to v1 behaviour while the host
still assumed v2. A v1 host ignores the line. It can't be mistaken for a handshake reply,
because those start with `MUTEPAD v`.

### Host → pad (v2)

| Line | Example | Meaning |
|---|---|---|
| `S1`, `S0` | `S1` | As in version 1. |
| `SX` | `SX` | Host is running but its mic is unavailable. Pad shows NO MIC. |
| `N<name>` | `NMicrophone (2- USB Audio CODEC )` | Name of the controlled mic. `N` alone clears it. |
| `L<level>` | `L42` | Input level, `0` to `100`. |
| `B<state><percent>` | `BL12` | Backlight for one state: `L` live, `M` muted, `N` no host. `0` to `100`. |

**`S`: state and heartbeat.** `S0`, `S1` and `SX` are the only heartbeat lines. A v2 host
sends one of them right after the handshake, immediately on any change, and at least every 1 s,
so the pad's 3 s NO HOST timeout now really means "no host" and never "no mic".

**`SX`: no mic.** Sent while the chosen mic is unplugged or disabled, or when the host is set to
follow the Windows default and there is no default capture device. The pad shows a NO MIC
screen (distinct from NO HOST) and ignores touches, as it does in NO HOST. There is no level
ring in NO MIC. A v1 host never sends `SX`. It goes silent instead, as before.

**`N`: mic name.** The full Windows device name, at most 64 characters. The host converts it to
printable ASCII (0x20 to 0x7E) first: accents are stripped (é becomes e) and anything else
becomes `?`. The host sends `N` after the handshake and whenever the controlled device changes.
In NO MIC the host still sends the name of the chosen mic if Windows knows it (an unplugged
device keeps its name), so the pad can show which mic is missing. It sends `N` alone only when
it has no name at all. The pad shows the name in small text and scrolls it when it is too wide
for the round screen.

**`L`: level.** The host reads the endpoint's peak meter, converts it to dBFS, and maps -60 dB to
0 dB linearly onto 0 to 100 (below -60 dB is 0). It sends at most 20 lines per second, only
when the value changes, plus one `L0` when the input goes quiet. The pad draws it as a ring
around the disc in LIVE. `L` lines do **not** count as a heartbeat.

**`B`: brightness.** Settings live on the host and are sent after every v2 handshake and when the
user changes them, so the pad stores nothing in flash. A pad that has never received `B` uses
its built-in defaults (LIVE 12 %, MUTED 80 %, NO HOST 30 %; 50 % for all three from pad firmware
3.0). The NO HOST value takes effect when the host goes away, using the last value received. NO
MIC uses the NO HOST brightness. From 3.0 the host has a single brightness setting, in 10 % steps,
and sends the same value for all three.

### Pad → host (v2)

| Line | Meaning |
|---|---|
| `P` | Finger down. |
| `R` | Finger up. Always follows a `P`. |

After a v2 handshake the pad sends `P`/`R` **instead of** `T`. The 300 ms debounce applies to `P`.
A dropped press also drops its matching release, so `P` and `R` always arrive in pairs.

The host decides what they mean, based on its mode setting:

| Host mode | On `P` | On `R` |
|---|---|---|
| Tap to toggle (default) | Toggle mute. | Nothing. |
| Hold to talk | Unmute. | Mute. |

A v2 host also accepts `T` as a toggle, which covers a pad that rebooted and is still in v1
behaviour.

### Tap feedback

This needs no new messages. After sending `T` or `P`, the pad marks a request as pending. Any
`S` line clears it, and the host always sends one immediately after handling a request. The pad
shows a brief pulse on every accepted touch, and a "waiting" look if the request is still
pending after 500 ms. A v1 host also replies with an immediate `S` after `T`, so this works
against either host version.

### Limits

The longest v2 line is `N` plus 64 characters, so v2 pads accept lines up to **79 characters**.
Longer lines are dropped, as in version 1.

### Firmware update

Not part of the line protocol. To update the pad, the host closes the session, drives DTR/RTS
to enter the ESP32 ROM bootloader, writes the image with the ESP32 serial bootloader protocol,
and resets the pad. After that it runs a fresh handshake to confirm the new `fw` version.

### Rules for later versions

- New host → pad lines are sent only to pads whose handshake reported a high enough version.
- New pad → host lines are sent only after a handshake at a high enough version.
- Existing lines never change meaning; replace them with new ones instead.

---

## Version 3 (MutePad 3.0)

Version 3 adds colour themes, screen rotation and a clip indicator. Everything in versions 1
and 2 still works unchanged, and the compatibility rules are the same as for version 2: the host
sends `HELLO 3`, a v3 pad replies `MUTEPAD v3 fw=... board=...`, a v2 pad replies
`MUTEPAD v2 ...` (the lower of the two versions), and a v1 pad ignores it (the host then falls
back as in version 2). New lines are sent only to v3 pads.

**After a v3 handshake** the host sends, in this order: `B` lines, `C` lines, `O`, `N`, `S`. Then
it streams `L` (and `K` when clipping) and keeps the 1 s `S` heartbeat.

### Host → pad (v3)

| Line | Example | Meaning |
|---|---|---|
| `C<state><bg><fg>` | `CL1E7B34FFFFFF` | Colours for one screen: `L` live, `M` muted, `N` no host, `X` no mic. `bg` and `fg` are 6 hex digits (RRGGBB, upper or lower case). |
| `O<rot>` | `O1` | Screen rotation in quarter turns clockwise, `0` to `3`. |
| `K` | `K` | The mic clipped (peak at or above -0.1 dBFS) just now. |

**`C`: colours.** A theme is just four `C` lines; the theme names live on the host. The pad
keeps colours in RAM, like brightness, and uses its built-in colours until it receives a `C`
line for that screen. The NO HOST colours take effect when the host goes away, using the last
values received. `fg` colours the icon, the words, the level ring and the flashes.

**`O`: rotation.** The whole screen rotates, and touch is remapped so taps still land where they
look. Because the screen is round, rotation only changes which way is up (useful when the pad is
mounted on its side or upside down). The host sends `O` after the handshake and when the user
changes it.

**`K`: clip.** The host sends `K` when the mic's input is clipping, at most once every 250 ms
while it continues. The pad shows a clip warning for 1.5 s after the last `K`, in LIVE only. `K`
is not a heartbeat.

How the host decides (host-side only; the pad just shows what it's told):

- The peak meter reads after any software mic level (the Windows slider, for mics without a
  hardware volume control), so the input's loudest reading is its clipping point times that
  gain, and the meter itself stops at 1.
- Many USB codecs clip in their analog stage below digital full scale (one tested at about
  -3 dBFS). The host learns that point per mic: clipped readings repeat the same top value,
  while speech peaks scatter, so a top pre-gain reading (at least -12 dBFS) hit three times
  within 0.03 dB becomes the clipping point. Until then it is taken as full scale.
- `K` is sent when a reading is within 0.1 dB of that top. Below -40 dB of software gain the
  host doesn't send `K`.

**Peak hold** needs no protocol: the 3.0 pad works it out from the `L` values, so it also works
with a 2.0 host. The highest recent level shows as a tick on the ring for 1 s, then falls at 60
level units a second, never below the current level.

---

## Version 4 (MutePad 3.1)

Version 4 adds animated scenes. Everything in versions 1 to 3 still works unchanged. The host
sends `HELLO 4`; a v4 pad replies `MUTEPAD v4 fw=... board=...`, older pads reply with their own
version as before. `A` is sent only to v4 pads.

**After a v4 handshake** the host sends, in this order: `B` lines, `C` lines, `A`, `O`, `N`, `S`.

### Host → pad (v4)

| Line | Example | Meaning |
|---|---|---|
| `A<scene>` | `A1` | Animated scene for the LIVE and MUTED screens: `0` none, `1` Kawaii Miku. One digit. |

**`A`: scene.** A scene replaces the mic icon and the state word on the LIVE and MUTED screens;
the mic name, level ring, peak tick, clip warning, spinner and touch flash still draw on top of
it (the name moves down onto the scene's snow, in dark text). NO HOST and NO MIC keep their normal screens. The scene's sky is the screen's `C`
background colour and the rings use its foreground colour, so a scene comes with a matching
theme. An unknown scene number means none. Every handshake turns the scene off until the host
sends `A` again, so a host that doesn't know about scenes never inherits one. Like the colours,
the scene is a theme setting on the host; older pads just get the theme's colours.

**Scene 1, Kawaii Miku.** A pixel-art Miku in a Santa hat and scarf, with snow falling. In LIVE
she dances, faster and bigger as the `L` level rises, and sings when it's loud; in MUTED she
closes her eyes and holds a finger to her lips. It is drawn on an 80 x 80 grid, scaled 3x, at
12.5 frames a second.

---

## Open questions

1. **Level while muted.** It isn't yet known whether the Windows peak meter still reports input
   while the endpoint is muted. If it does, the pad could show a dim ring in MUTED ("you're
   talking while muted"). This needs checking on real hardware before the MUTED screen is decided.
2. **Level range.** -60 dB to 0 dB is a starting guess. It should be tuned against the real mic
   so normal speech fills most of the ring.
