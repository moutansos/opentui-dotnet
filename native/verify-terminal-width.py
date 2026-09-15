"""Replay packaged renderer ANSI with mosh-style, per-codepoint cursor advancement.

This is a focused VT subset for the fixture, not a full terminal emulator. It checks
ASCII markers and box sides against native cell snapshots at each OSC checkpoint.
"""
import ctypes
import json
import locale
import os
import pty
import re
import subprocess
import sys

libc = ctypes.CDLL(None)
libc.wcwidth.argtypes = [ctypes.c_wchar]
libc.wcwidth.restype = ctypes.c_int


def use_utf8_locale():
    """libc wcwidth needs a UTF-8 LC_CTYPE; names vary between distributions."""
    for name in ("C.UTF-8", "C.utf8", "en_US.UTF-8", ""):
        try:
            locale.setlocale(locale.LC_CTYPE, name)
        except locale.Error:
            continue
        if libc.wcwidth("界") == 2 and libc.wcwidth("A") == 1:
            return
    raise SystemExit("No UTF-8 LC_CTYPE locale available; install one (for example C.UTF-8).")


use_utf8_locale()
escape = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1bP.*?\x1b\\|\x1b[()][A-Z0-9]|\x1b.", re.DOTALL)


def replay(output):
    cells = {}
    x = y = 0
    saved_cursor = (0, 0)
    checkpoints = []
    position = 0
    while position < len(output):
        char = output[position]
        if char == "\x1b":
            match = escape.match(output, position)
            assert match, repr(output[position:position + 80])
            sequence = match.group()
            position = match.end()
            if sequence.startswith("\x1b]777;"):
                expected = json.loads(sequence[6:-1])
                assert len(expected) == 21, expected  # two sides plus one marker per row
                checkpoints.append([(cx, cy, chr(cp), cells.get((cx, cy)))
                                    for cx, cy, cp in expected if cells.get((cx, cy)) != chr(cp)])
            elif sequence.startswith("\x1b["):
                params, command = sequence[2:-1], sequence[-1]
                if command in "Hf":
                    values = [int(v or "1") for v in params.split(";")]
                    y, x = values[0] - 1, (values[1] if len(values) > 1 else 1) - 1
                elif command == "J" and params in ("2", "3"):
                    cells.clear()
                elif command == "s" and not params:
                    saved_cursor = (x, y)
                elif command == "u" and not params:
                    x, y = saved_cursor
                elif command not in "mhlcntqup":
                    raise AssertionError("Unhandled CSI: " + repr(sequence))
            continue
        position += 1
        if char == "\r":
            x = 0
        elif char == "\n":
            y += 1
        elif char >= " ":
            width = libc.wcwidth(char)
            assert width >= 0, repr(char)
            if width:
                cells[x, y] = char
                for continuation in range(1, width):
                    cells[x + continuation, y] = ""
                x += width
    assert len(checkpoints) == 4, checkpoints
    return checkpoints


master, slave = pty.openpty()
try:
    for compatible in (False, True):
        result = subprocess.run(
            sys.argv[1:] + ["--terminal-width-check"] + (["--mosh"] if compatible else []),
            stdin=slave, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            env={**os.environ, "TERM": "xterm-256color"}, timeout=30,
        )
        assert result.returncode == 0, result.stderr
        assert result.stderr == b"", result.stderr
        checkpoints = replay(result.stdout.decode("utf-8"))
        if compatible:
            assert all(not errors for errors in checkpoints), checkpoints
        else:
            assert checkpoints[0], "Fixture must reproduce emoji drift without compatibility mode"
    print("Terminal width compatibility passed: initial, diff, forced and resized frames")
finally:
    os.close(slave)
    os.close(master)
