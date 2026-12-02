"""Protocol-level check of a v3 pad: negotiates v3, sends every v3 line (themes, all four
rotations, clip bursts) mixed with state and level traffic, and fails if the pad reboots
(boot announcement) or stops answering the handshake.

    python v3_probe.py COM7
"""

import sys
import time

import serial

PORT = sys.argv[1] if len(sys.argv) > 1 else "COM7"

THEMES = [
    ["CL1E7B34FFFFFF", "CMD0021BFFFFFF", "CNE69500000000", "CX3D4A66C8D0E0"],  # Classic
    ["CL0B5CADFFFFFF", "CME66100FFFFFF", "CN5D5D5DFFFFFF", "CX2B2B3AD0D0E0"],  # Colour-blind safe
    ["CL00000000FF5A", "CMFF0000FFFFFF", "CNFFFF00000000", "CX000000FFFFFF"],  # High contrast
    ["CL06140C5FD38D", "CM2A0707FF5C5C", "CN1C1606E0B040", "CX0C10188090A8"],  # Midnight
    ["CL1A6FA0F0FAFF", "CME0457BFFFFFF", "CNBFE6F50E3A5A", "CX1E2A40A8D8EA"],  # Snow Miku
]


def main() -> int:
    ser = serial.Serial()
    ser.baudrate = 115200
    ser.timeout = 0.02
    ser.dtr = False
    ser.rts = False
    ser.port = PORT
    ser.open()
    rx = b""
    failures = []

    def send(line: str) -> None:
        ser.write((line + "\n").encode("ascii"))

    def drain(seconds: float) -> list:
        nonlocal rx
        lines = []
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            rx += ser.read(256)
            while b"\n" in rx:
                line, rx = rx.split(b"\n", 1)
                text = line.decode("ascii", "replace").strip()
                if text:
                    lines.append(text)
        return lines

    def hello() -> str:
        ser.reset_input_buffer()
        send("HELLO 3")
        for text in drain(0.5):
            if text.startswith("MUTEPAD v"):
                return text
        return ""

    reply = hello()
    print("handshake:", reply)
    if not reply.startswith("MUTEPAD v3 "):
        print("FAIL: pad did not negotiate v3")
        return 1

    send("BL40")
    send("BM40")
    send("BN40")
    send("NProbe mic")
    t0 = time.monotonic()
    for i, theme in enumerate(THEMES * 2):
        for line in theme:
            send(line)
        send(f"O{i % 4}")
        for state in ("S0", "S1", "SX", "S0"):
            send(state)
            for lvl in (0, 30, 60, 90, 100):
                send(f"L{lvl}")
                send("K")
                time.sleep(0.02)
        for text in drain(0.3):
            if text.startswith("MUTEPAD boot"):
                failures.append(f"pad rebooted during theme {i}: {text}")
            else:
                print("pad said:", text)
    send("O0")
    for line in THEMES[0]:
        send(line)
    send("S0")
    print(f"sent {len(THEMES) * 2} themes x 4 states with clips and rotations in {time.monotonic() - t0:.1f}s")

    reply = hello()
    print("handshake after:", reply)
    if not reply.startswith("MUTEPAD v3 "):
        failures.append("pad stopped answering the handshake")

    ser.close()
    for f in failures:
        print("FAIL:", f)
    print("OK" if not failures else f"{len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
