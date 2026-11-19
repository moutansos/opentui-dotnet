#!/usr/bin/env python3
"""Real native stdout/PTY evidence, distinct from memory TTY isolation. No input host claim."""
import errno
import os
from pathlib import Path
import pty
import select
import subprocess
import sys
import termios
import time

executable = os.path.abspath(sys.argv[1])
evidence = Path(sys.argv[2])
evidence.mkdir(parents=True, exist_ok=True)
for mode in ("restore", "cancel", "error"):
    master, slave = pty.openpty()
    try:
        before = termios.tcgetattr(slave)
        child = subprocess.Popen([executable, "--pty", mode], stdin=slave, stdout=slave, stderr=subprocess.PIPE,
                                 env={**os.environ, "TERM": "xterm-256color", "COLUMNS": "1", "LINES": "1"})
        output = bytearray()
        deadline = time.monotonic() + 20
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                child.kill()
                raise TimeoutError(mode)
            ready, _, _ = select.select([master], [], [], min(remaining, 0.1))
            if ready:
                try:
                    data = os.read(master, 65536)
                except OSError as error:
                    if error.errno == errno.EIO:
                        break
                    raise
                if not data:
                    break
                output.extend(data)
            elif child.poll() is not None:
                break
        _, errors = child.communicate(timeout=5)
        (evidence / (mode + ".ansi")).write_bytes(output)
        (evidence / (mode + ".stderr")).write_bytes(errors)
        assert child.returncode == 0, (mode, errors)
        assert "PTY-88界".encode() in output, (mode, output)
        assert b"\x1b[" in output and b"255;0;0" in output, (mode, output)
        assert b"\x1b[?1049h" in output, (mode, output)
        assert termios.tcgetattr(slave) == before, "Session changed host termios input modes"
        if mode == "restore":
            assert b"\x1b[?1049l" in output and b"PTY-RESTORED" in output
            assert errors == b"", errors
        else:
            assert b"\x1b[?1049l" not in output, "cancel must not claim restoration"
            if mode == "error":
                assert errors == b"PTY-OUTPUT-FAILED-CANCELLED-NOT-RESTORED\n", errors
            else:
                assert b"PTY-CANCELLED-NOT-RESTORED" in output and errors == b""
    finally:
        os.close(slave)
        os.close(master)
print("Native stdout PTY draw/normal restoration/explicit cancel/actual output failure passed")
