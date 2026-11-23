#!/usr/bin/env python3
"""Run the actual DragDemo through the source-linked sandbox host on a real PTY."""
import fcntl
import os
import pty
import select
import struct
import subprocess
import sys
import termios
import time

master, slave = pty.openpty()
process = None
output = bytearray()
try:
    fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
    before = termios.tcgetattr(slave)
    process = subprocess.Popen([os.path.abspath(sys.argv[1]), '--drag-pty'], stdin=slave,
                               stdout=slave, stderr=subprocess.PIPE,
                               env={**os.environ, 'TERM': 'xterm-256color'})
    deadline = time.monotonic() + 15
    sent_exit = False
    while process.poll() is None:
        assert time.monotonic() < deadline, ('DragDemo did not finish', bytes(output[-2000:]))
        if select.select([master], [], [], 0.05)[0]:
            output.extend(os.read(master, 65536))
        if not sent_exit and '╭'.encode() in output and b' drag ' in output:
            assert not (termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO)), 'stdin was not in raw mode'
            os.write(master, b'q')
            sent_exit = True
    while select.select([master], [], [], 0)[0]:
        output.extend(os.read(master, 65536))
    error = process.stderr.read().decode()
    assert process.returncode == 0, error
    assert sent_exit, ('DragDemo exited without drawing its panel', bytes(output[-2000:]))
    assert b'\x1b[?1049h' in output and b'\x1b[?1049l' in output, 'alternate screen not set/restored'
    assert b'DRAG-DEMO-RESTORED' in output and termios.tcgetattr(slave) == before, 'terminal not restored'
    print('DragDemo painted its panel, exited via tree key routing and restored the real PTY')
finally:
    if process is not None and process.poll() is None:
        process.kill()
        process.wait()
    os.close(slave)
    os.close(master)
