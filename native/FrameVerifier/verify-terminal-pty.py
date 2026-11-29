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

for mode in ('alternate', 'main', 'signal', 'hangup', 'pipe', 'cancel-batch', 'suspended-hangup', 'blocked-pipe',
             'split-pipe', 'split-cancel-batch', 'split-nonblocking-tty'):
    master, slave = pty.openpty()
    process = None
    pipe_reader = pipe_writer = None
    nonblocking = None
    received = bytearray()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
        before = termios.tcgetattr(slave)
        if mode == 'blocked-pipe':
            # Fill an ordinary blocking pipe before the child starts, without touching its flags.
            pipe_reader, pipe_writer = os.pipe()
            filler = b'z' * fcntl.fcntl(pipe_writer, fcntl.F_GETPIPE_SZ)
            assert os.write(pipe_writer, filler) == len(filler)
        if mode == 'split-nonblocking-tty':
            # A separate output file description has O_NONBLOCK; stdin keeps its original flags.
            nonblocking = os.open(os.ttyname(slave), os.O_WRONLY | os.O_NONBLOCK | os.O_NOCTTY)
            output_flags = fcntl.fcntl(nonblocking, fcntl.F_GETFL)
        input_flags = fcntl.fcntl(slave, fcntl.F_GETFL)
        pipe = mode in ('pipe', 'split-pipe')
        stdout = nonblocking if nonblocking is not None else pipe_writer if mode == 'blocked-pipe' else subprocess.PIPE if pipe else slave
        process = subprocess.Popen([os.path.abspath(sys.argv[1]), '--terminal-lifecycle', mode],
                                   stdin=slave, stdout=stdout,
                                   stderr=subprocess.PIPE, env={**os.environ, 'TERM': 'xterm-256color'})
        fd = process.stdout.fileno() if pipe else master
        deadline = time.monotonic() + 10

        def until(marker):
            while marker not in received:
                assert process.poll() is None, (mode, marker, bytes(received), process.stderr.read())
                remaining = deadline - time.monotonic()
                assert remaining > 0 and select.select([fd], [], [], remaining)[0], (mode, marker, bytes(received))
                received.extend(os.read(fd, 65536))

        def raw():
            return not (termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO))

        if mode == 'blocked-pipe':
            os.close(pipe_writer)
            pipe_writer = None
            while not raw():
                assert process.poll() is None and time.monotonic() < deadline, mode
                time.sleep(0.01)
        else:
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
        elif pipe:
            process.stdout.close()
            os.write(master, b'w')  # A new frame now writes to the disconnected transport.
        elif mode in ('cancel-batch', 'split-cancel-batch'):
            os.write(master, b'ab')
            until(b'CLOSE FENCE')
        elif mode == 'suspended-hangup':
            os.write(master, b's')
            until(b'SUSPEND FENCE')
            assert termios.tcgetattr(slave) == before
            os.write(master, b'shell-input\n')
            assert select.select([slave], [], [], 2)[0], 'Suspended host consumed shell input'
            assert os.read(slave, 4096) == b'shell-input\n'
            os.close(master)
            master = -1
        elif mode == 'blocked-pipe':
            started_close = time.monotonic()
            process.send_signal(signal.SIGTERM)
            assert process.wait(timeout=8) == 0, (mode, process.stderr.read())
            assert 4.5 <= time.monotonic() - started_close < 8, 'Owner did not enforce the five-second deadline'
            assert os.read(pipe_reader, len(filler) + 4096) == filler and os.read(pipe_reader, 1) == b'', 'Stale output reached pipe'
        elif nonblocking is not None:
            os.write(master, b'w')
            assert select.select([process.stderr], [], [], 3)[0], 'Host did not admit pressure write'
            assert process.stderr.readline() == b'PRESSURE ACCEPTED\n'
            # Stop reading the master; independently fill the shared PTY queue to EAGAIN.
            while True:
                try:
                    assert time.monotonic() < deadline, 'Nonblocking PTY did not saturate'
                    os.write(nonblocking, b'z' * 4096)
                except BlockingIOError:
                    break
            started_close = time.monotonic()
            process.send_signal(signal.SIGTERM)
            assert process.wait(timeout=8) == 0, mode
            assert 4.5 <= time.monotonic() - started_close < 8, 'Nonblocking PTY did not honor the graceful close deadline'
            assert fcntl.fcntl(nonblocking, fcntl.F_GETFL) == output_flags, 'Host changed stdout descriptor flags'

        # A dead transport must not wait for theoretical restoration (five-second grace).
        assert process.wait(timeout=3) == 0, (mode, process.stderr.read())
        assert process.stderr.read() == b'', mode
        if master != -1:  # Linux PTY termios cannot be queried after its master is gone.
            assert termios.tcgetattr(slave) == before, ('close', mode)
            assert fcntl.fcntl(slave, fcntl.F_GETFL) == input_flags, ('stdin flags', mode)
        print(f'Host terminal lifecycle {mode} passed')
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        if master != -1:
            os.close(master)
        if pipe_reader is not None:
            os.close(pipe_reader)
        if pipe_writer is not None:
            os.close(pipe_writer)
        if nonblocking is not None:
            os.close(nonblocking)
