#!/usr/bin/env python3
"""Capture Kitty and Sixel bytes from the production image sandbox demo on a PTY."""
import argparse
import base64
import fcntl
import os
import pty
import re
import select
import struct
import subprocess
import termios
import time


def verify(command):
    master, slave = pty.openpty()
    process = None
    wire = bytearray()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
        original = termios.tcgetattr(slave)
        flags = fcntl.fcntl(slave, fcntl.F_GETFL)
        isolated = ('OPENTUI_', 'OTUI_SHOW_STATS', 'SSH_', 'MOSH_', 'TERM_', 'TMUX', 'STY', 'ZELLIJ')
        env = {key: value for key, value in os.environ.items() if not key.startswith(isolated)}
        env['TERM'] = 'xterm-256color'
        process = subprocess.Popen(command, stdin=slave, stdout=slave, stderr=subprocess.PIPE, env=env)
        deadline = time.monotonic() + 15

        def until(pattern, start=0):
            while True:
                match = re.search(pattern, wire[start:])
                if match:
                    return start + match.end(), match
                remaining = deadline - time.monotonic()
                assert remaining > 0 and select.select([master], [], [], remaining)[0], (pattern, bytes(wire[start:]))
                wire.extend(os.read(master, 65536))

        until(rb'\x1b\[c')
        os.write(master, b'\x1b[?1;2c')
        until(b'Native images')
        until(rb'\x1b\[14t')

        start = len(wire)
        os.write(master, b'k')
        end, upload = until(rb'\x1b_Ga=t,f=24,s=48,v=32,i=(\d+),m=1,q=2;([A-Za-z0-9+/=]+)\x1b\\', start)
        end, final_chunk = until(rb'\A\x1b_Gm=0,q=2;([A-Za-z0-9+/=]+)\x1b\\', end)
        pixels = base64.b64decode(upload[2] + final_chunk[1], validate=True)
        assert len(pixels) == 48 * 32 * 3 and pixels[:3] == bytes((0, 0, 220))
        until(rb'\x1b_Ga=p,i=' + upload[1] + rb',p=\d+,c=\d+,r=\d+[^\x1b]+\x1b\\', end)

        start = len(wire)
        os.write(master, b's')
        until(rb'\x1b_Ga=d,[^\x1b]+\x1b\\', start)
        assert b'\x1bP0;1;0q' not in wire[start:], 'Sixel requires pixel geometry'
        os.write(master, b'\x1b[4;480;800t')
        end, sixel = until(rb'\x1bP0;1;0q"1;1;(\d+);(\d+)#0;2;[\x20-\x7E]+\x1b\\', start)
        assert 0 < int(sixel[1]) <= 300 and 0 < int(sixel[2]) <= 160

        os.write(master, b'\x03')
        until(rb'\x1b\[\?1049l', end)
        assert process.wait(timeout=5) == 0, process.stderr.read()
        assert not process.stderr.read()
        assert termios.tcgetattr(slave) == original
        assert fcntl.fcntl(slave, fcntl.F_GETFL) == flags
        print('Image sandbox PTY: Kitty upload and placement, Sixel raster, and terminal restoration passed')
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('executable')
    parser.add_argument('--executable-arg', action='append', default=[])
    args = parser.parse_args()
    verify([args.executable, *args.executable_arg, '--demo', 'image', '--interactive'])
