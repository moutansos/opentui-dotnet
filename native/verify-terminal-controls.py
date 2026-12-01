#!/usr/bin/env python3
"""Drive the production terminal-controls sandbox demo and capture its exact PTY packets."""
import argparse
import fcntl
import os
import pty
import select
import struct
import subprocess
import termios
import time


def verify(command, supported):
    master, slave = pty.openpty()
    process = None
    wire = bytearray()
    try:
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack('HHHH', 24, 80, 0, 0))
        original = termios.tcgetattr(slave)
        flags = fcntl.fcntl(slave, fcntl.F_GETFL)
        # The endpoint is this PTY fixture, independent of the shell's terminal or multiplexer.
        env = {**os.environ, 'TERM': 'xterm-256color'}
        for name in ('TERM_PROGRAM', 'TERM_FEATURES', 'WT_SESSION', 'TMUX', 'STY', 'ZELLIJ', 'ZELLIJ_SESSION_NAME',
                     'ZELLIJ_PANE_ID', 'OPENTUI_NOTIFICATION_PROTOCOL', 'OPENTUI_NOTIFICATIONS',
                     'SSH_CONNECTION', 'SSH_CLIENT', 'SSH_TTY', 'MOSH_CONNECTION', 'VTE_VERSION', 'TERMUX_VERSION'):
            env.pop(name, None)
        process = subprocess.Popen(command, stdin=slave, stdout=slave, stderr=subprocess.PIPE, env=env)
        deadline = time.monotonic() + 15

        def until(marker, start=0):
            while wire.find(marker, start) == -1:
                remaining = deadline - time.monotonic()
                assert remaining > 0 and select.select([master], [], [], remaining)[0], (marker, bytes(wire[start:]))
                wire.extend(os.read(master, 65536))
            return wire.find(marker, start) + len(marker)

        def press(key, marker):
            start = len(wire)
            os.write(master, key)
            return until(marker, start)

        until(b'\x1b[c')  # End of startup queries.
        assert b'\x1b]7501;?\x1b\\' in wire
        reply = b'\x1b[?1;2c'
        if supported:
            reply = b'\x1b]99;i=opentui-notifications:p=?;p=title\x07\x1b]7501;?:states=idle,working\x1b\\' + reply
        os.write(master, reply)
        until(b'Terminal controls')
        assert not termios.tcgetattr(slave)[3] & (termios.ICANON | termios.ECHO)
        assert b'\x1b[?1049h' in wire

        if supported:
            show = b'\x1b[6;3H\x1b[?25h'
            for key, style in zip(b'1234560', (2, 1, 6, 5, 4, 3, 0)):
                press(bytes([key]), f'\x1b[{style} q'.encode() + show)
            press(b'c', b'\x1b]12;#12ab34\x07' + show)
            press(b'v', b'\x1b[?25l')
            press(b'v', b'\x1b[0 q' + show)
            press(b'm', b'\x1b]22;crosshair\x1b\\')
            press(b't', b'\x1b]0;OpenTUI terminal controls\x07')
            press(b'b', b'\x1b]111\x07')
            press(b'n', b'\x1b]99;i=opentui-1:p=title:e=1:d=0;VGVybWluYWwgY29udHJvbHM=\x1b\\'
                        b'\x1b]99;i=opentui-1:p=body:e=1:d=1;SGVsbG8gZnJvbSBPcGVuVFVJ\x1b\\')
            press(b'p', b'\x1b]7501;state=working:id=opentui-demo:progress=50:app=opentui:title=U2FuZGJveA==:'
                        b'msg=VHJ5aW5nIHRlcm1pbmFsIGNvbnRyb2xz\x1b\\')
            press(b'x', b'\x1b]7501;state=clear:id=opentui-demo\x1b\\')
        else:
            start = len(wire)
            press(b'n', b'Notification unavailable')
            press(b'p', b'Program status unavailable')
            assert not any(packet in wire[start:] for packet in (b'\x1b]99;i=opentui-', b'\x1b]777;notify;', b'\x1b]9;', b'\x1b]7501;state='))

        # Bypass the demo's q cleanup so only the Session's native close path can restore controls.
        closed = len(wire)
        os.write(master, b'\x03')
        tail = until(b'\x1b]22;\x1b\\', closed)
        tail = until(b'\x1b[?1049l', tail)
        tail = until(b'\x1b]0;\x07', tail)
        tail = until(b'\x1b]12;default\x07\x1b]112\x07\x1b[0 q\x1b[?25h', tail)
        until(b'\x1b[?25h', tail)  # Native cursor settle retry.
        assert process.wait(timeout=3) == 0, process.stderr.read()
        assert not process.stderr.read()
        assert termios.tcgetattr(slave) == original
        assert fcntl.fcntl(slave, fcntl.F_GETFL) == flags
        assert wire.count(b'\x1b]111\x07') == int(supported), 'Background reset must be explicit'
        assert b'\x1b]7501;state=' not in wire[closed:], 'Shutdown must not send status reports'
        print(f'Terminal controls PTY ({"supported" if supported else "unsupported"}) and restoration passed')
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)


def capture_uninitialized_pty(command):
    master, slave = pty.openpty()
    try:
        # Leave input waiting on a real controlling terminal, with echo disabled by the fixture.
        settings = termios.tcgetattr(slave)
        settings[3] &= ~termios.ECHO
        termios.tcsetattr(slave, termios.TCSANOW, settings)
        flags = fcntl.fcntl(slave, fcntl.F_GETFL)
        sentinel = b'memory-input-sentinel\n'
        os.write(master, sentinel)
        result = subprocess.run(command, stdin=slave, stdout=slave, stderr=subprocess.PIPE,
                                start_new_session=True, preexec_fn=lambda: fcntl.ioctl(0, termios.TIOCSCTTY, 0), timeout=15)
        assert (result.returncode, result.stderr) == (0, b''), result
        assert termios.tcgetattr(slave) == settings, 'Uninitialized Session changed terminal modes'
        assert fcntl.fcntl(slave, fcntl.F_GETFL) == flags, 'Uninitialized Session changed terminal flags'
        assert select.select([slave], [], [], 0)[0], 'Uninitialized Session consumed terminal input'
        assert os.read(slave, 4096) == sentinel, 'Uninitialized Session changed terminal input'
        wire = bytearray()
        while select.select([master], [], [], 0)[0]:
            wire.extend(os.read(master, 65536))
        return bytes(wire)
    finally:
        os.close(slave)
        os.close(master)


def verify_uninitialized(executable):
    memory = [executable, '--memory-terminal-controls-check']
    detached = subprocess.run(memory, stdin=subprocess.DEVNULL, capture_output=True, start_new_session=True, timeout=15)
    assert (detached.returncode, detached.stdout, detached.stderr) == (0, b'', b''), detached
    assert not capture_uninitialized_pty(memory), 'Memory controls wrote to their controlling terminal'
    print('Terminal controls memory frame equivalence and PTY isolation passed')

    stdout = [executable, '--stdout-terminal-controls-check']
    baseline = capture_uninitialized_pty([*stdout, 'baseline'])
    controlled = capture_uninitialized_pty([*stdout, 'controls'])
    assert b'\x1b[1;2H\x1b[?25h' in baseline, baseline  # Legacy cursor in a real stdout frame.
    assert controlled == baseline, (controlled, baseline)
    print('Terminal controls uninitialized stdout frame equivalence on a PTY passed')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('executable')
    parser.add_argument('--executable-arg', action='append', default=[])
    args = parser.parse_args()
    executable = os.path.abspath(args.executable)
    command = [executable, *args.executable_arg, '--demo', 'terminal-controls', '--interactive']
    for supported in (True, False):
        verify(command, supported)
    verify_uninitialized(executable)
