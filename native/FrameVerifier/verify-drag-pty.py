#!/usr/bin/env python3
"""Run a sandbox pointer demo through the source-linked host on a real PTY."""
import fcntl
import os
import pty
import re
import select
import struct
import subprocess
import sys
import termios
import time

master, slave = pty.openpty()
process = None
output = bytearray()
diagnostics = bytearray()
selection = sys.argv[2:] == ['--selection']
demo = 'TextSelectionDemo' if selection else 'DragDemo'
badge = b'[custom badge]'
badge_osc52 = b'\x1b]52;c;W2N1c3RvbSBiYWRnZV0=\x1b\\'
try:
    fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
    before = termios.tcgetattr(slave)
    env = {**os.environ, 'TERM': 'xterm-256color'}
    if selection:
        # The real PTY stands in for a remote terminal. Copy must never touch the process clipboard.
        for name in ('TMUX', 'STY', 'ZELLIJ', 'ZELLIJ_SESSION_NAME', 'ZELLIJ_PANE_ID', 'TERM_PROGRAM'):
            env.pop(name, None)
        env['SSH_CONNECTION'] = '127.0.0.1 1 127.0.0.1 2'
    process = subprocess.Popen([os.path.abspath(sys.argv[1]), '--selection-pty' if selection else '--drag-pty'], stdin=slave,
                               stdout=slave, stderr=subprocess.PIPE, env=env)
    deadline = time.monotonic() + 15
    sent_exit, sent_drag, sent_caps, sent_copy = False, False, False, False
    sources = [master, process.stderr.fileno()]
    while process.poll() is None:
        assert time.monotonic() < deadline, (f'{demo} did not finish', bytes(output[-2000:]))
        for source in select.select(sources, [], [], 0.05)[0]:
            chunk = os.read(source, 65536)
            if not chunk:
                sources.remove(source)
            (output if source == master else diagnostics).extend(chunk)
        if selection and not sent_caps and b'\x1b[c' in output:
            os.write(master, b'\x1bP1+r4d73=78\x1b\\\x1b[?1;2c')
            sent_caps = True
        if selection and not sent_drag and badge in output and (match := re.search(rb'SELECTION-DEMO-READY (\d+) (\d+)\r?\n', diagnostics)):
            assert b'Alt+C: copy' in output and b'Alt+V: paste into focused editor' in output, 'Clipboard shortcuts missing from the presented frame.'
            col, row = map(int, match.groups())
            os.write(master, f'\x1b[<0;{col};{row}M\x1b[<32;{col + 3};{row}M\x1b[<0;{col + 3};{row}m'.encode())
            sent_drag = True
        if selection and sent_drag and not sent_copy and b': [custom badge]' in output:
            assert b'\x1b]52;' not in output, 'Selection touched the clipboard before the explicit copy key.'
            os.write(master, b'\x1bc')
            sent_copy = True
        ready = sent_copy and badge_osc52 in output if selection else '╭'.encode() in output and b' drag ' in output
        if not sent_exit and ready:
            assert not (termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO)), 'stdin was not in raw mode'
            os.write(master, b'\x1b' if selection else b'q')
            sent_exit = True
    while select.select([master], [], [], 0)[0]:
        output.extend(os.read(master, 65536))
    diagnostics.extend(process.stderr.read())
    error = diagnostics.decode()
    assert process.returncode == 0, error
    assert sent_exit, (f'{demo} exited without drawing its result', bytes(output[-2000:]))
    assert b'\x1b[?1049h' in output and b'\x1b[?1049l' in output, 'alternate screen not set/restored'
    marker = b'SELECTION-DEMO-RESTORED' if selection else b'DRAG-DEMO-RESTORED'
    assert marker in output and termios.tcgetattr(slave) == before, 'terminal not restored'
    result = 'selected its badge via SGR mouse and copied it only on Alt+C' if selection else 'painted its panel'
    print(f'{demo} {result}, exited via tree key routing and restored the real PTY')
finally:
    if process is not None and process.poll() is None:
        process.kill()
        process.wait()
    os.close(slave)
    os.close(master)
