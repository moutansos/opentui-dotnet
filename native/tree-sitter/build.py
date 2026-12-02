"""Prepare the optional native Tree-sitter package on linux-x64/glibc."""

import argparse
import fcntl
import hashlib
import json
import os
import platform
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request


HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
OUTPUT = ROOT / '.build_output/tree-sitter'
BINARY = 'libbbt-opentui-tree-sitter.so'


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def check(path, expected):
    if digest(path) != expected:
        raise ValueError(f'Tree-sitter checksum mismatch: {path}')


def source(name, pin, directory, offline):
    archive = OUTPUT / 'sources' / f'{name}-{pin["commit"]}.tar.gz'
    if not archive.is_file():
        if offline:
            raise FileNotFoundError(f'Locked Tree-sitter source missing: {archive} (--offline)')
        url = f'https://codeload.github.com/{pin["repository"]}/tar.gz/{pin["commit"]}'
        print(f'Restoring {name} {pin["version"]}', flush=True)
        download = directory / archive.name
        with urllib.request.urlopen(url, timeout=60) as response, download.open('wb') as stream:
            shutil.copyfileobj(response, stream)
        check(download, pin['sha256'])
        os.replace(download, archive)

    check(archive, pin['sha256'])
    with tarfile.open(archive) as bundle:
        bundle.extractall(directory, filter='data')
    extracted = directory / f'{name}-{pin["commit"]}'
    check(extracted / 'LICENSE', digest(HERE / 'notices' / pin['license']))
    return extracted


def build(offline):
    if platform.system() != 'Linux' or platform.machine() != 'x86_64' or platform.libc_ver()[0] != 'glibc':
        raise RuntimeError('Tree-sitter package build requires linux-x64/glibc')

    lock = HERE / 'sources.lock.json'
    manifest = json.loads(lock.read_bytes())
    for file, expected in manifest['queries'].items():
        check(ROOT / 'Bbt.OpenTui.TreeSitter' / 'Queries' / file, expected)

    compiler = os.environ.get('CC', 'cc')
    compiler_version = subprocess.check_output([compiler, '--version'])
    build_id = hashlib.sha256(compiler_version + lock.read_bytes() + Path(__file__).read_bytes()).hexdigest()
    destination = OUTPUT / 'linux-x64'
    destination.mkdir(parents=True, exist_ok=True)
    (OUTPUT / 'sources').mkdir(exist_ok=True)
    sha = destination / (BINARY + '.sha256')
    image = destination / BINARY
    fingerprint = destination / 'build-id'

    with (OUTPUT / 'build.lock').open('w') as gate:
        fcntl.flock(gate, fcntl.LOCK_EX)
        if image.is_file() and sha.is_file() and fingerprint.is_file() and fingerprint.read_text() == build_id:
            check(image, sha.read_text())
            print(f'Verified Tree-sitter linux-x64: {image.stat().st_size:,} bytes')
            return

        # Keep the temporary build on the output filesystem for atomic publication.
        with tempfile.TemporaryDirectory(prefix='build-', dir=OUTPUT) as temp:
            work = Path(temp)
            inputs = {name: source(name, pin, work, offline) for name, pin in manifest['sources'].items()}
            core = inputs['tree-sitter'] / 'lib'
            typescript = inputs['tree-sitter-typescript']
            markdown = inputs['tree-sitter-markdown']
            grammars = [inputs['tree-sitter-javascript'], typescript / 'typescript', typescript / 'tsx',
                        markdown / 'tree-sitter-markdown', markdown / 'tree-sitter-markdown-inline',
                        inputs['tree-sitter-zig']]
            flags = ['-std=c11', '-D_DEFAULT_SOURCE', '-D_POSIX_C_SOURCE=200112L', '-O2', '-fPIC', '-fvisibility=hidden']
            obj = work / 'core.o'
            subprocess.run([compiler, *flags, '-I', core / 'include', '-c', core / 'src/lib.c', '-o', obj], check=True)
            objects = [obj]
            for grammar in grammars:
                src = grammar / 'src'
                for file in ('parser.c', 'scanner.c'):
                    if not (src / file).is_file():
                        continue
                    obj = work / f'{len(objects)}.o'
                    subprocess.run([compiler, *flags, '-I', src, '-c', src / file, '-o', obj], check=True)
                    objects.append(obj)

            # Export the public C API and language entry points; hide the scanner implementation symbols.
            exports = work / 'exports.map'
            exports.write_text('''{ global: ts_*; tree_sitter_javascript; tree_sitter_typescript;
                tree_sitter_tsx; tree_sitter_markdown; tree_sitter_markdown_inline; tree_sitter_zig;
                local: *; };\n''')
            subprocess.run([compiler, '-shared', '-Wl,-z,defs', '-Wl,-Bsymbolic-functions', '-Wl,--strip-all',
                            '-Wl,--version-script=' + str(exports), *objects, '-o', work / BINARY], check=True)
            (work / sha.name).write_text(digest(work / BINARY))
            (work / fingerprint.name).write_text(build_id)
            for name in (BINARY, sha.name, fingerprint.name):
                os.replace(work / name, destination / name)
            print(f'Prepared Tree-sitter linux-x64: {image.stat().st_size:,} bytes')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--offline', action='store_true', help='Use only checksum-pinned cached source archives')
    build(parser.parse_args().offline)
