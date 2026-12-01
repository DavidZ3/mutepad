"""Stand-in for the Windows daemon, for testing the board over serial.

Does the HELLO handshake, keeps a simulated mute state, sends it on change and
every second, and flips it whenever the board sends "T". Optionally stops the
heartbeat partway through so you can watch the board fall back to NO HOST.

    python fake_host.py                      # auto-detect the CH343, run 60 s
    python fake_host.py --port COM7 --duration 90 --stop-heartbeat-at 60

Needs pyserial (the ESP-IDF Python env has it).
"""

import argparse
import sys
import time

import serial
from serial.tools import list_ports

CH343_VID = 0x1A86
HELLO_REPLY = "MUTEPAD v1"


def find_port() -> str:
    ports = [p.device for p in list_ports.comports() if p.vid == CH343_VID]
    if not ports:
        sys.exit("no CH343 (VID 1A86) serial port found")
    return ports[0]


def open_no_reset(port: str) -> serial.Serial:
    # DTR/RTS drive EN/GPIO0 through the auto-download circuit: keep both
    # released *before* opening so the board does not reset.
    ser = serial.Serial()
    ser.baudrate = 115200
    ser.timeout = 0.05
    ser.dtr = False
    ser.rts = False
    ser.port = port
    ser.open()
    return ser


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--port")
    ap.add_argument("--duration", type=float, default=60.0)
    ap.add_argument("--stop-heartbeat-at", type=float, default=None,
                    help="seconds after start to stop sending state (board should show NO HOST ~3 s later)")
    ap.add_argument("--muted", action="store_true", help="start muted")
    args = ap.parse_args()

    port = args.port or find_port()
    ser = open_no_reset(port)
    t0 = time.monotonic()

    def log(msg: str) -> None:
        print(f"[{time.monotonic() - t0:6.2f}] {msg}", flush=True)

    def send(line: str) -> None:
        ser.write((line + "\n").encode("ascii"))

    # Handshake
    ser.reset_input_buffer()
    send("HELLO")
    rx = b""
    deadline = time.monotonic() + 2.0
    ok = False
    while time.monotonic() < deadline and not ok:
        rx += ser.read(256)
        while b"\n" in rx:
            line, rx = rx.split(b"\n", 1)
            text = line.decode("ascii", "replace").strip()
            if text == HELLO_REPLY:
                ok = True
                break
            if text:
                log(f"ignored before handshake: {text!r}")
    if not ok:
        log("FAIL: no handshake reply")
        return 1
    log(f"handshake OK on {port}")

    muted = args.muted
    taps_total = 0
    taps_after_stop = 0
    heartbeat = True
    send("S1" if muted else "S0")
    log(f"state -> {'MUTED' if muted else 'LIVE'}")
    last_beat = time.monotonic()

    while time.monotonic() - t0 < args.duration:
        elapsed = time.monotonic() - t0
        if heartbeat and args.stop_heartbeat_at is not None and elapsed >= args.stop_heartbeat_at:
            heartbeat = False
            log("heartbeat stopped: board should show NO HOST within ~3 s and ignore taps")

        rx += ser.read(256)
        while b"\n" in rx:
            line, rx = rx.split(b"\n", 1)
            text = line.decode("ascii", "replace").strip()
            if text == "T":
                taps_total += 1
                if not heartbeat:
                    taps_after_stop += 1
                    log("T received after heartbeat stopped (unexpected)")
                    continue
                muted = not muted
                send("S1" if muted else "S0")
                last_beat = time.monotonic()
                log(f"T -> state {'MUTED' if muted else 'LIVE'}")
            elif text:
                log(f"unexpected line: {text!r}")

        if heartbeat and time.monotonic() - last_beat >= 1.0:
            send("S1" if muted else "S0")
            last_beat = time.monotonic()

    ser.close()
    log(f"done: {taps_total} taps, {taps_after_stop} after heartbeat stopped")
    return 0


if __name__ == "__main__":
    sys.exit(main())
