"""Exercise production CliRenderer cancellation/failure and restoration using a real PTY."""
import fcntl
import os
import pty
import select
import struct
import subprocess
import sys
import termios
import time

executable = os.path.abspath(sys.argv[1])
for fail in (False, True):
    master, slave = pty.openpty()
    process = None
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
        before = termios.tcgetattr(slave)
        process = subprocess.Popen(
            [executable, "--host-check", "--interactive"] + (["--fail-handler"] if fail else []),
            stdin=slave, stdout=slave, stderr=subprocess.PIPE,
            env={**os.environ, "TERM": "xterm-256color"},
        )
        output = bytearray()
        saw_raw = False
        deadline = time.monotonic() + 15
        while process.poll() is None:
            assert time.monotonic() < deadline, "Host failed to shut down"
            current = termios.tcgetattr(slave)
            saw_raw |= not bool(current[3] & (termios.ICANON | termios.ECHO))
            if select.select([master], [], [], 0.02)[0]:
                output.extend(os.read(master, 65536))
        while select.select([master], [], [], 0)[0]:
            output.extend(os.read(master, 65536))
        assert process.returncode == 0, process.stderr.read().decode()
        assert termios.tcgetattr(slave) == before, "Host failed to restore stdin termios"
        assert b"\x1b[?1049h" in output, "Native alternate screen setup missing"
        assert b"\x1b[?1049l" in output, "Native alternate screen restoration missing"
        if not fail:
            assert saw_raw, "Input reader never entered raw mode"
            # Native diff output can skip unchanged cells and insert cursor moves mid-word.
            # The sandbox independently verifies the complete updated native frame.
            assert b"Background dispa" in output and b"ch completed" in output, output
        print("Host PTY handler-failure restoration passed" if fail else "Host PTY cancellation restoration passed")
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)
