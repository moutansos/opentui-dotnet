#!/usr/bin/env python3
"""Observable stdin-consumption guard, NOT syscall tracing or an input-host test."""
import os
import pty
import subprocess
import sys
import termios
import tty

executable = os.path.abspath(sys.argv[1])
for term in ("dumb", "xterm-256color"):
    master, slave = pty.openpty()
    try:
        # Fixture mode only: queued bytes, no canonical-line buffering or echo.
        tty.setraw(slave)
        before = termios.tcgetattr(slave)
        sentinel = b"opentui-88-unconsumed-stdin"
        assert os.write(master, sentinel) == len(sentinel)
        child = subprocess.run([executable], stdin=slave, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                               env={**os.environ, "TERM": term, "COLUMNS": "1", "LINES": "1"}, timeout=30)
        assert child.returncode == 0, child.stderr
        assert child.stdout == b"OK\n" and child.stderr == b"", (child.stdout, child.stderr)
        assert termios.tcgetattr(slave) == before, "memory renderer changed fixture input modes"
        os.set_blocking(slave, False)
        remaining = bytearray()
        while True:
            try:
                chunk = os.read(slave, 4096)
            except BlockingIOError:
                break
            if not chunk:
                break
            remaining.extend(chunk)
        assert remaining == sentinel, "memory renderer consumed stdin bytes"
    finally:
        os.close(slave)
        os.close(master)
print("Memory TTY stdin sentinel untouched and modes unchanged (not a syscall trace)")
