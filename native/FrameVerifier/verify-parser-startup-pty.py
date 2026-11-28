#!/usr/bin/env python3
"""Real Linux PTY; scripted terminal replies are not emulator/hardware support evidence."""
import fcntl
import os
import pty
import select
import struct
import subprocess
import sys
import termios
import time

for mode in ('Managed', 'Native', 'Shadow'):
    master, slave = pty.openpty()
    process = None
    wire = bytearray()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
        before = termios.tcgetattr(slave)
        process = subprocess.Popen([sys.argv[1], '--terminal-parser-startup', mode], stdin=slave,
                                   stdout=slave, stderr=subprocess.PIPE,
                                   env={**os.environ, 'TERM': 'xterm-256color'})
        deadline = time.monotonic() + 9

        def until(marker):
            while marker not in wire:
                left = deadline - time.monotonic()
                assert left > 0 and select.select([master], [], [], left)[0], (mode, marker, wire)
                wire.extend(os.read(master, 65536))

        def wait_past_retired_window():
            delay_end = time.monotonic() + .65  # Exceeds the retired fixed 500 ms reply timeout.
            while time.monotonic() < delay_end:
                if select.select([master], [], [], max(0, delay_end - time.monotonic()))[0]:
                    wire.extend(os.read(master, 65536))

        until(b'INITIAL SCREEN')
        assert not (termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO)), mode
        assert wire.count(b'\x1b[c') == 1 and wire.rfind(b'\x1b[6n') < wire.index(b'\x1b[c'), (mode, wire)
        os.write(master, b'p\x1b[?1004;')
        until(b'CHUNK PARKED')  # The owner already processed the first read.
        wait_past_retired_window()
        os.write(master, b'x\x1b[?1004;')  # `x` is incompatible with the old prefix and must be typed.
        until(b'FRESH-TYPING')
        wait_past_retired_window()
        os.write(master, b'1$y\x1b[?62c\x1b[1;2R\x1b[?0u\x1b[97;65uq')
        until(b'PARSER STARTUP RESTORED')
        assert process.wait(timeout=2) == 0 and process.stderr.read() == b'', mode
        assert wire.count(b'\x1b[?1049h') == wire.count(b'\x1b[?1049l') == 1, (mode, wire)
        assert termios.tcgetattr(slave) == before, mode
        print(f'Host parser startup DA1/fresh typing/slow reply/Kitty/restoration ({mode}) passed')
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)
