#!/usr/bin/env python3
"""Exercise both captured streams and normal/error restoration on an actual PTY."""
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


INPUT_READY = b'CONSOLE-INPUT-READY'
COPY_PREVIEW = re.compile(rb'Selected:(?: |\x1b\[[0-9;]*[Hm])*CONSOLE')


def check(executable, command):
    master, slave = pty.openpty()
    process = None
    screen, diagnostics = bytearray(), bytearray()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
        before = termios.tcgetattr(slave)
        env = {**os.environ, 'TERM': 'xterm-256color', 'OTUI_SHOW_STATS': '0'}
        process = subprocess.Popen([executable, '--console-overlay', '--verify'], stdin=slave,
                                   stdout=slave, stderr=subprocess.PIPE, env=env)
        sources = [master, process.stderr.fileno()]
        deadline = time.monotonic() + 15
        sent = sent_copy = sent_replies = False
        while process.poll() is None:
            assert time.monotonic() < deadline, (command, INPUT_READY in screen, sent_copy, sent,
                                                 bytes(screen[-2000:]), bytes(diagnostics))
            for source in select.select(sources, [], [], 0.10)[0]:
                chunk = os.read(source, 65536)
                if not chunk:
                    sources.remove(source)
                (screen if source == master else diagnostics).extend(chunk)
            if not sent_replies and b'\x1b[c' in screen:
                os.write(master, b'\x1b[?1;2c')
                sent_replies = True
            if not sent and all(marker in screen for marker in
                                (b'CONSOLE-STDOUT', b'CONSOLE-STDERR', b'CONSOLE-LOGGER')):
                assert not diagnostics, 'Console.Error escaped capture'
                assert not (termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO))
                if command == b'q' and not COPY_PREVIEW.search(screen):
                    if not sent_copy and INPUT_READY in screen:
                        # The 40%-high bottom panel's first log row is terminal row 17.
                        # Drag across CONSOLE, then explicitly request the in-scene copy preview.
                        os.write(master, b'\x1b[<0;1;17M\x1b[<32;7;17M\x1b[<0;7;17m\x1b[99;6u')
                        sent_copy = True
                    continue
                if command is None:
                    process.terminate()  # The host owns SIGTERM while the terminal is active.
                else:
                    os.write(master, command)
                sent = True

        while select.select([master], [], [], 0)[0]:
            screen.extend(os.read(master, 65536))
        diagnostics.extend(process.stderr.read())
        assert process.returncode == 0 and sent, (bytes(screen[-2000:]), bytes(diagnostics))
        setup = screen.index(b'\x1b[?1049h')
        restore = screen.index(b'\x1b[?1049l')
        for marker in (b'CONSOLE-STDOUT', b'CONSOLE-STDERR', b'CONSOLE-LOGGER'):
            assert setup < screen.index(marker) < restore
        assert b'\x1b]777;capture-only\x07' not in screen
        assert b'\\x1B]777;capture-only\\x07' in screen
        assert b'\x1b]52;' not in screen
        if command == b'q':
            preview = COPY_PREVIEW.search(screen)
            assert sent_copy and preview and setup < screen.index(INPUT_READY) < preview.start() < restore
        assert screen.index(b'CONSOLE-RESTORED-OUT') > restore
        assert diagnostics == b'CONSOLE-RESTORED-ERROR\n', bytes(diagnostics)
        assert termios.tcgetattr(slave) == before
        if command == b'f':
            assert setup < screen.index(b'Console: host failure') < restore
            assert setup < screen.index(b'Console example failure') < restore
        else:
            assert b'Console: host failure' not in screen
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)


if __name__ == '__main__':
    for key in (b'q', b'f', None):
        check(os.path.abspath(sys.argv[1]), key)
    print('Console overlay captured stdout, stderr and ILogger, previewed an explicit copy, displayed a fault, and restored the real PTY and both writers.')
