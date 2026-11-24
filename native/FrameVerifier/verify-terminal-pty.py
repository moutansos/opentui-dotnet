#!/usr/bin/env python3
"""Verify CliRenderer transition fences and real stdin/stdout disconnection."""
import fcntl
import os
import pty
import select
import signal
import struct
import subprocess
import sys
import termios
import time

for mode in ('alternate', 'main', 'signal', 'hangup', 'pipe'):
    master, slave = pty.openpty()
    process = None
    received = bytearray()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
        before = termios.tcgetattr(slave)
        process = subprocess.Popen([os.path.abspath(sys.argv[1]), '--terminal-lifecycle', mode],
                                   stdin=slave, stdout=subprocess.PIPE if mode == 'pipe' else slave,
                                   stderr=subprocess.PIPE, env={**os.environ, 'TERM': 'xterm-256color'})
        fd = process.stdout.fileno() if mode == 'pipe' else master
        deadline = time.monotonic() + 10

        def until(marker):
            while marker not in received:
                assert process.poll() is None, (mode, marker, bytes(received), process.stderr.read())
                remaining = deadline - time.monotonic()
                assert remaining > 0 and select.select([fd], [], [], remaining)[0], (mode, marker, bytes(received))
                received.extend(os.read(fd, 65536))

        def raw():
            return not (termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO))

        until(b'LEASE ACTIVE')
        assert raw(), mode
        if mode in ('alternate', 'main'):
            os.write(master, b's')
            until(b'SUSPEND FENCE')
            assert termios.tcgetattr(slave) == before, ('suspend', mode)
            if mode == 'alternate':
                assert received.count(b'\x1b[?1049h') == received.count(b'\x1b[?1049l') == 1, received
            process.send_signal(signal.SIGUSR1)
            until(b'resumed phase')
            assert raw(), ('resume', mode)
            os.write(master, b'\x03')
            until(b'CLOSE FENCE')
            assert received.count(b'\x1b[?u') == 1, 'Resume repeated startup detection'
            if mode == 'alternate':
                assert received.count(b'\x1b[?1049h') == received.count(b'\x1b[?1049l') == 2, received
            else:
                assert b'\x1b[?1049h' not in received and b'\x1b[?1049l' not in received, received
        elif mode == 'signal':
            process.send_signal(signal.SIGTERM)
            until(b'CLOSE FENCE')
            assert b'\x1b[?1049l' in received, received
        elif mode == 'hangup':
            os.close(master)
            master = -1
        elif mode == 'pipe':
            process.stdout.close()
            os.write(master, b'w')  # A new frame now writes to the disconnected transport.

        # A dead transport must not wait for theoretical restoration (five-second grace).
        assert process.wait(timeout=3) == 0, (mode, process.stderr.read())
        assert process.stderr.read() == b'', mode
        if mode != 'hangup':  # Linux PTY termios cannot be queried after its master is gone.
            assert termios.tcgetattr(slave) == before, ('close', mode)
        print(f'Host terminal lifecycle {mode} passed')
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        if master != -1:
            os.close(master)
