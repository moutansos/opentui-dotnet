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

    with archive.open('rb') as stream:
        if hashlib.file_digest(stream, 'sha256').hexdigest() != pin['sha256']:
            raise ValueError(f'Tree-sitter checksum mismatch: {archive}')
        stream.seek(0)
        with tarfile.open(fileobj=stream, mode='r:gz') as bundle:
            bundle.extractall(directory, filter='data')
    extracted = directory / f'{name}-{pin["commit"]}'
    check(extracted / 'LICENSE', digest(HERE / 'notices' / pin['license']))
    return extracted


def compile_native(compiler, pins, work, offline):
    inputs = {name: source(name, pin, work, offline) for name, pin in pins.items()}
    core = inputs['tree-sitter'] / 'lib'
    typescript = inputs['tree-sitter-typescript']
    markdown = inputs['tree-sitter-markdown']
    grammars = [inputs['tree-sitter-javascript'], typescript / 'typescript', typescript / 'tsx',
                markdown / 'tree-sitter-markdown', markdown / 'tree-sitter-markdown-inline',
                inputs['tree-sitter-zig']]
    # __FILE__ in C assertions survives stripping. Keep it relative to a stable
    # source prefix even when the checkout and extraction directories change.
    flags = ['-std=c11', '-D_DEFAULT_SOURCE', '-D_POSIX_C_SOURCE=200112L', '-O2', '-fPIC', '-fvisibility=hidden',
             f'-ffile-prefix-map={work}=/usr/src/bbt-opentui-tree-sitter', '-Werror=date-time']
    obj = work / 'core.o'
    # Match the upstream include paths so Unicode headers come from the pinned source.
    subprocess.run([compiler, *flags, '-I', core / 'src', '-I', core / 'include',
                    '-c', core / 'src/lib.c', '-o', obj], check=True)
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
    image = work / BINARY
    subprocess.run([compiler, '-shared', '-Wl,-z,defs', '-Wl,-Bsymbolic-functions', '-Wl,--strip-all',
                    '-Wl,--version-script=' + str(exports), *objects, '-o', image], check=True)
    return image


def build(offline, rebuild, pack_snapshot):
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
        if not rebuild and pack_snapshot is None and image.is_file() and sha.is_file() and fingerprint.is_file() and fingerprint.read_text() == build_id:
            check(image, sha.read_text())
            print(f'Using cached Tree-sitter linux-x64 for local build: {image.stat().st_size:,} bytes')
            return

        # Keep the temporary build on the output filesystem for atomic publication.
        prefix = 'pack-rebuild-' if pack_snapshot is not None else 'build-'
        with tempfile.TemporaryDirectory(prefix=prefix, dir=OUTPUT) as temp:
            work = Path(temp)
            built = compile_native(compiler, manifest['sources'], work, offline or pack_snapshot is not None)
            expected = digest(built)
            print(f'Clean Tree-sitter linux-x64 build in {work}: {built.stat().st_size:,} bytes, SHA-256 {expected}', flush=True)
            if pack_snapshot is not None:
                candidate, snapshot = pack_snapshot
                # The cached image, its sidecar and its build ID are all editable.
                # Packaging trusts only the independent rebuild from locked sources.
                sidecar = candidate.with_name(candidate.name + '.sha256')
                if built.read_bytes() != candidate.read_bytes() or sidecar.read_text() != expected:
                    raise ValueError(f'Tree-sitter package asset does not match the clean rebuild: {candidate}. '
                                     'Run python3 native/tree-sitter/build.py --rebuild before packing.')
                # Never let NuGet read the shared cache after this comparison. It
                # uses this invocation's clean rebuild and a checksum made from it.
                snapshot.mkdir(mode=0o700, parents=True)
                shutil.copyfile(built, snapshot / BINARY)
                (snapshot / sha.name).write_text(expected)
                print(f'Tree-sitter package asset is byte-identical to the clean rebuild; snapshot: {snapshot}', flush=True)
                return

            (work / sha.name).write_text(expected)
            (work / fingerprint.name).write_text(build_id)
            for name in (BINARY, sha.name, fingerprint.name):
                os.replace(work / name, destination / name)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--offline', action='store_true', help='Use only checksum-pinned cached source archives')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--rebuild', action='store_true', help='Ignore cached native output and build from locked sources')
    mode.add_argument('--pack-snapshot', type=Path, nargs=2, metavar=('LIBRARY', 'DIRECTORY'),
                      help='Verify the package input against a fresh offline build and stage that build in a new directory')
    args = parser.parse_args()
    build(args.offline, args.rebuild, args.pack_snapshot)
