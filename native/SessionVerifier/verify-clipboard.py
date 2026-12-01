#!/usr/bin/env python3
"""Exercise production clipboard wrappers in one built SessionVerifier executable."""
import argparse
import ctypes
import os
import pty
import select
import socket
import subprocess
import termios
import time


def without_displays():
    excluded = {'DISPLAY', 'WAYLAND_DISPLAY', 'WAYLAND_SOCKET', 'WSL_DISTRO_NAME', 'WSL_INTEROP'}
    return {key: value for key, value in os.environ.items() if key not in excluded}


def verify_pty(command, env, supported):
    master, slave = pty.openpty()
    wire = bytearray()
    try:
        original = termios.tcgetattr(slave)
        with subprocess.Popen([*command, 'pty', 'supported' if supported else 'unsupported'],
                              stdin=slave, stdout=slave, stderr=subprocess.PIPE, env=env) as process:
            try:
                deadline = time.monotonic() + 12
                while process.poll() is None:
                    assert time.monotonic() < deadline, bytes(wire)
                    if select.select([master], [], [], 0.1)[0]:
                        wire.extend(os.read(master, 65536))
                while select.select([master], [], [], 0)[0]:
                    wire.extend(os.read(master, 65536))
                error = process.stderr.read()
                assert process.returncode == 0 and not error, (process.returncode, error, bytes(wire))
            finally:
                if process.poll() is None:
                    process.kill()
        start, end = b'CLIPBOARD-BEFORE', b'CLIPBOARD-AFTER'
        expected = b'\x1b]52;c;aMOpIOS4lA==\x1b\\\x1b]52;p;\x1b\\' if supported else b''
        assert start + expected + end in wire, bytes(wire)
        assert wire.count(b'\x1b]52;') == (2 if supported else 0), bytes(wire)
        assert wire.index(b'\x1b[?1049l') > wire.index(end)
        assert termios.tcgetattr(slave) == original
        print(f'Clipboard OSC 52 PTY ({"positive Ms" if supported else "negative Ms/no bytes"}) passed', flush=True)
    finally:
        os.close(slave)
        os.close(master)


def threads(pid):
    base = f'/proc/{pid}/task'
    result = {}
    for tid in os.listdir(base):
        try:
            with open(f'{base}/{tid}/comm') as name:
                result[tid] = name.read().strip()
        except FileNotFoundError:
            pass
    return result


def verify_worker_shutdown(command, env):
    # Use the production libxcb connection worker with a TCP peer that reads its real X11
    # setup request but never replies. No fake clipboard library or scheduler is involved.
    try:
        ctypes.CDLL('libxcb.so.1')
    except OSError:
        print('Clipboard X11 worker check skipped: libxcb.so.1 is unavailable', flush=True)
        return
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        listener.listen()
        listener.settimeout(10)
        port = listener.getsockname()[1]
        x11_env = {**env, 'DISPLAY': f'127.0.0.1:{port - 6000}', 'XAUTHORITY': '/dev/null'}
        with subprocess.Popen([*command, 'blocked-x11'], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                              stderr=subprocess.PIPE, env=x11_env) as process:
            def line(expected):
                assert select.select([process.stdout], [], [], 10)[0], expected
                assert process.stdout.readline() == expected, expected

            def send(value):
                process.stdin.write(value + b'\n')
                process.stdin.flush()

            try:
                line(b'START\n')
                before = threads(process.pid)
                send(b'read')
                connection, _ = listener.accept()
                with connection:
                    connection.settimeout(10)
                    handshake = b''
                    while len(handshake) < 12:
                        part = connection.recv(12 - len(handshake))
                        assert part
                        handshake += part
                    assert handshake[0:1] in (b'l', b'B'), handshake
                    active = threads(process.pid)
                    # pthread inherits the checked Context owner's Linux thread name.
                    workers = [tid for tid, name in active.items() if tid not in before and name.startswith('OpenTUI Context')]
                    assert len(workers) == 1, (before, active)
                    send(b'cancel')
                    line(b'PENDING\n')
                    assert workers[0] in threads(process.pid), 'Shared X11 worker is still holding the setup socket.'
                    send(b'close')
                    line(b'CLOSED\n')
                    assert connection.recv(1) == b'', 'The real X11 connection remained open.'
                    assert workers[0] not in threads(process.pid), 'The native X11 worker survived Context close.'
                send(b'exit')
                output, error = process.communicate(timeout=10)
                assert process.returncode == 0 and not error, (output, error)
                print(output.decode().strip(), flush=True)
            finally:
                if process.poll() is None:
                    process.kill()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('executable')
    parser.add_argument('--backend', choices=['x11', 'wayland'], help='round trip using only this already-running display')
    args = parser.parse_args()
    command = [args.executable, '--clipboard']
    env = without_displays()
    if args.backend:
        display = 'DISPLAY' if args.backend == 'x11' else 'WAYLAND_DISPLAY'
        env[display] = os.environ[display]
        subprocess.run([*command, 'roundtrip'], env=env, check=True, timeout=40)
        return
    subprocess.run([*command, 'no-display'], env=env, check=True, timeout=40)
    verify_pty(command, env, True)
    verify_pty(command, env, False)
    verify_worker_shutdown(command, env)


if __name__ == '__main__':
    main()
