"""Verify packaged memory renderer with an actual TTY available, without interaction."""
import os
import pty
import subprocess
import sys
import termios

executable = os.path.abspath(sys.argv[1])
command = [sys.argv[2], executable] if len(sys.argv) == 3 else [executable]
master, slave = pty.openpty()
try:
    before = termios.tcgetattr(slave)
    for term in ("dumb", "xterm-256color"):
        result = subprocess.run(
            command, stdin=slave, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            env={**os.environ, "TERM": term, "COLUMNS": "1", "LINES": "1"}, timeout=30,
        )
        assert result.returncode == 0, result.stderr
        assert result.stdout == b"OK\n", result.stdout
        assert result.stderr == b"", result.stderr
        assert termios.tcgetattr(slave) == before, "Terminal modes changed during memory rendering"
    print("Headless TTY isolation passed")
finally:
    os.close(slave)
    os.close(master)
