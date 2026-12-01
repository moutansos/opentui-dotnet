#!/usr/bin/env python3
"""Production native frame and owner scheduling contract; not the full cutover gate."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def run(*args, env=None, cwd=ROOT):
    print('+ ' + ' '.join(map(str, args)), flush=True)
    subprocess.run(args, cwd=cwd, check=True, timeout=420, env=env)


def main():
    scratch = Path(tempfile.mkdtemp(prefix='opentui-frame-verification-', dir='/tmp/opencode'))
    success = False
    try:
        run('python3', 'native/AbiGenerator/generate.py', '--check')
        for mode, command, options in [
            ('jit', 'build', []),
            ('trimmed-jit', 'publish', ['-r', 'linux-x64', '--self-contained', 'true', '-p:PublishTrimmed=true', '-p:PublishAot=false']),
            ('nativeaot', 'publish', ['-r', 'linux-x64', '--self-contained', 'true', '-p:PublishAot=true']),
        ]:
            output = scratch / mode
            run('dotnet', command, 'native/FrameVerifier', '-c', 'Release', '--artifacts-path', scratch / (mode + '-build'), '--output', output, *options)
            run(output / 'FrameVerifier', '--report')
            for value, expected in [('YeS', 'true'), ('0', 'false')]:
                run(output / 'FrameVerifier', '--diagnostics-env', expected, env={**os.environ, 'OTUI_SHOW_STATS': value})
            dump = scratch / (mode + '-hit-grid')
            dump.mkdir()
            run(output / 'FrameVerifier', '--diagnostics-dump', cwd=dump)
            run('python3', 'native/verify-headless.py', output / 'FrameVerifier')
            run('python3', 'native/FrameVerifier/verify-drag-pty.py', output / 'FrameVerifier')
            run('python3', 'native/FrameVerifier/verify-drag-pty.py', output / 'FrameVerifier', '--selection')
            run('python3', 'native/verify-host.py', output / 'FrameVerifier',
                '--case', 'cancel', '--case', 'fail', '--case', 'input', '--case', 'input-delayed',
                '--case', 'input-invalid', '--case', 'protocol', '--case', 'split-mode', '--case', 'streaming-footer',
                '--case', 'palette', '--case', 'palette-native', '--case', 'palette-shadow')
            run('python3', 'native/verify-host.py', output / 'FrameVerifier', '--executable-arg=--sandbox',
                '--case', 'menu', '--case', 'menu-stop', '--case', 'menu-editor-stop', '--case', 'menu-animation-stop',
                '--case', 'menu-select', '--case', 'editor', '--case', 'timeline', '--case', 'post-processing', '--case', 'rendering-diagnostics')
            run('python3', 'native/FrameVerifier/verify-terminal-pty.py', output / 'FrameVerifier')
            run('python3', 'native/FrameVerifier/verify-parser-startup-pty.py', output / 'FrameVerifier')
            run('python3', 'native/verify-terminal-controls.py', output / 'FrameVerifier', '--executable-arg=--sandbox')
            run('python3', 'native/verify-console-overlay.py', output / 'FrameVerifier')
        success = True
        print('Native frame driver contract JIT/trim/AOT passed (NOT full library compatibility).')
    finally:
        if success:
            shutil.rmtree(scratch)  # Only this run's newly allocated, successful scratch.
        else:
            print(f'Failure diagnostics retained: {scratch}')


if __name__ == '__main__':
    main()
