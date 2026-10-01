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
for mode in ("cancel", "fail", "input", "menu", "editor"):
    master, slave = pty.openpty()
    process = None
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", 24, 80, 0, 0))
        before = termios.tcgetattr(slave)
        arguments = {
            "cancel": ["--host-check", "--interactive"],
            "fail": ["--host-check", "--interactive", "--fail-handler"],
            "input": ["--input-check"],
            "menu": [],
            "editor": ["--demo", "editable-wrapped-text", "--interactive"],
        }[mode]
        process = subprocess.Popen(
            [executable] + arguments,
            stdin=slave, stdout=slave, stderr=subprocess.PIPE,
            env={**os.environ, "TERM": "xterm-256color"},
        )
        output = bytearray()
        saw_raw = False
        sent_input = False
        deadline = time.monotonic() + 15
        while process.poll() is None:
            assert time.monotonic() < deadline, "Host failed to shut down"
            current = termios.tcgetattr(slave)
            saw_raw |= not bool(current[3] & (termios.ICANON | termios.ECHO))
            if select.select([master], [], [], 0.02)[0]:
                output.extend(os.read(master, 65536))
            ready = {"input": b"Input ready", "menu": b"Sandbox", "editor": b"edit buffer"}.get(mode)
            if ready and ready in output and not sent_input:
                sent_input = True
                if mode == "input":
                    # Exercise the real byte source, including multibyte scalars, modified navigation,
                    # and bracketed paste split inside Unicode and both delimiters.
                    for value in "A界\x1b[1;2B\x1b[200~paste😀\x1b[201~\r".encode():
                        os.write(master, bytes([value]))
                        time.sleep(0.002)
                elif mode == "menu":
                    os.write(master, b"\x1b[Bq")
                else:
                    os.write(master, "\x1b[200~界😀\x1b[201~".encode())
                    time.sleep(0.15)
                    os.write(master, b"\x1b")
        while select.select([master], [], [], 0)[0]:
            output.extend(os.read(master, 65536))
        assert process.returncode == 0, process.stderr.read().decode()
        assert termios.tcgetattr(slave) == before, "Host failed to restore stdin termios"
        assert b"\x1b[?1049h" in output, "Native alternate screen setup missing"
        assert b"\x1b[?1049l" in output, "Native alternate screen restoration missing"
        if mode != "fail":
            assert saw_raw, "Input reader never entered raw mode"
            # Native diff output can skip unchanged cells and insert cursor moves mid-word.
            # The sandbox independently verifies the complete updated native frame.
            if mode == "cancel":
                assert b"Background dispa" in output and b"ch completed" in output, output
            if mode in ("input", "menu", "editor"):
                assert sent_input, "Keyboard-driven screen never became ready"
        print(f"Host PTY {mode} restoration passed")
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)
