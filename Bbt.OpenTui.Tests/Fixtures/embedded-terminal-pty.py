"""Relay a fixed local child through a real Linux PTY for the embedded-terminal tests.

Relay commands on stdin are 'write HEX' and 'resize COLUMNS ROWS'. Stdout is
the raw PTY master stream. Child assertions and relay diagnostics go to stderr.
"""

import errno
import fcntl
import os
import pty
import select
import struct
import subprocess
import sys
import termios
import tty


def set_size(fd, columns, rows):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack('HHHH', rows, columns, 0, 0))


def expect(data):
    received = bytearray()
    while len(received) < len(data):
        chunk = os.read(0, len(data) - len(received))
        if not chunk:
            raise EOFError(f'PTY input ended while expecting {data!r}; got {received!r}')
        received.extend(chunk)
    if received != data:
        raise ValueError(f'Expected {data!r}, got {received!r}')


def child():
    if not os.isatty(0) or not os.isatty(1) or os.get_terminal_size(0) != (10, 5):
        raise RuntimeError('Expected a 10x5 PTY on stdin and stdout')
    os.write(1, b'\x1b[?1;1000;1004;1006;2004h\x1b[5n\x1b[1;32mPTY\x1b[0m\r\nABCDEFGHIJKLMNO')
    expect(b'\x1b[0n\x1b[I\x1b[<0;2;2M\x1b[<0;2;2m\x1bOA\x1b[200~one\ntwo\x1b[201~')
    os.write(1, b'\x1b[5n')  # The status query is a handshake: the child received every byte above.
    expect(b'\x1b[0nr')
    if os.get_terminal_size(0) != (6, 5):
        raise RuntimeError(f'Expected resized PTY, got {os.get_terminal_size(0)}')
    os.write(1, b'\r\nSIZE 6')


def relay():
    master, slave = pty.openpty()
    try:
        tty.setraw(slave)
        set_size(slave, 10, 5)
        child_process = subprocess.Popen([sys.executable, __file__, '--child'], stdin=slave, stdout=slave)
    finally:
        os.close(slave)
    commands = bytearray()
    try:
        while True:
            ready, _, _ = select.select([master, 0], [], [])
            if master in ready:
                try:
                    output = os.read(master, 4096)
                except OSError as error:
                    if error.errno != errno.EIO:  # Linux signals the slave's close with EIO.
                        raise
                    output = b''
                if not output:
                    return child_process.wait(timeout=2)
                sys.stdout.buffer.write(output)
                sys.stdout.buffer.flush()
            if 0 in ready:
                chunk = os.read(0, 4096)
                if not chunk:
                    return 1
                commands.extend(chunk)
                while b'\n' in commands:
                    line, _, commands = commands.partition(b'\n')
                    command, *args = line.split()
                    if command == b'write':
                        remaining = memoryview(bytes.fromhex(args[0].decode('ascii')))
                        while remaining:
                            remaining = remaining[os.write(master, remaining):]
                    elif command == b'resize':
                        set_size(master, *map(int, args))
                    else:
                        raise ValueError(f'Unsupported relay command: {command!r}')
    finally:
        os.close(master)
        if child_process.poll() is None:
            child_process.kill()
            child_process.wait(timeout=2)


if __name__ == '__main__':
    if sys.argv[1:] == ['--child']:
        child()
    else:
        sys.exit(relay())
