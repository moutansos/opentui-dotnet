"""Prepare checksum-pinned Tree-sitter assets for selected Linux RIDs."""

import argparse
import fcntl
import hashlib
import json
import os
import platform
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request


HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
OUTPUT = ROOT / '.build_output/tree-sitter'
BINARY = 'libbbt-opentui-tree-sitter.so'
TARGETS = {
    'linux-x64': ('Advanced Micro Devices X86-64', {'libc.so.6'}),
    'linux-musl-x64': ('Advanced Micro Devices X86-64', {'libc.so', 'libc.musl-x86_64.so.1'}),
    'linux-arm64': ('AArch64', {'libc.so.6'}),
    'linux-musl-arm64': ('AArch64', {'libc.so', 'libc.musl-aarch64.so.1'}),
}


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


def check_target(image, rid):
    machine, allowed = TARGETS[rid]
    elf = subprocess.check_output(['readelf', '-h', '-d', '--version-info', image],
                                  text=True, env={**os.environ, 'LC_ALL': 'C'})
    needed = re.findall(r'\(NEEDED\).*\[([^\]]+)\]', elf)
    glibc = 'Name: GLIBC_' in elf
    if (not re.search(r'^\s*Class:\s+ELF64$', elf, re.M)
            or not re.search(r'^\s*Data:.*little endian$', elf, re.M)
            or not re.search(r'^\s*Type:\s+DYN\b', elf, re.M)
            or not re.search(r'^\s*Machine:\s+' + re.escape(machine) + r'$', elf, re.M)
            or len(needed) != 1 or needed[0] not in allowed or glibc != ('-musl-' not in rid)):
        raise ValueError(f'Tree-sitter ELF does not match {rid}: {image} (NEEDED: {needed}). '
                         'Select a C compiler and sysroot for that RID.')


def select_compiler(rid):
    target_variable = 'TREE_SITTER_CC_' + rid.upper().replace('-', '_')
    command = os.environ.get(target_variable) or os.environ.get('TREE_SITTER_CC') or os.environ.get('CC') or 'cc'
    compiler = shutil.which(command)
    if compiler is None:
        raise FileNotFoundError(f'Tree-sitter compiler not found for {rid}: {command} ({target_variable})')
    # Retain the invocation name: the same executable can act as different compiler drivers.
    return os.path.abspath(compiler)


def prepare(rid, pins, inputs, work, offline, rebuild, snapshot):
    compiler = select_compiler(rid)
    compiler_version = subprocess.check_output([compiler, '--version'], env={**os.environ, 'LC_ALL': 'C'})
    build_id = hashlib.sha256(b'\0'.join([rid.encode(), os.fsencode(compiler), digest(Path(compiler)).encode(),
                                         compiler_version, *inputs])).hexdigest()
    destination = OUTPUT / rid
    image = destination / BINARY
    sha = image.with_name(BINARY + '.sha256')
    fingerprint = destination / 'build-id'

    def cached_identity(expected):
        return f'{build_id}\n{expected}\n'

    if not rebuild and snapshot is None and image.is_file() and sha.is_file() and fingerprint.is_file():
        expected = sha.read_text()
        if fingerprint.read_text() == cached_identity(expected):
            check(image, expected)
            check_target(image, rid)
            print(f'Using cached Tree-sitter {rid} for local build: {image.stat().st_size:,} bytes')
            return

    work.mkdir()
    built = compile_native(compiler, pins, work, offline or snapshot is not None)
    check_target(built, rid)
    expected = digest(built)
    print(f'Clean Tree-sitter {rid} build: {built.stat().st_size:,} bytes, SHA-256 {expected}', flush=True)
    if snapshot is not None:
        # Packaging trusts the clean rebuild, not the editable cache and its checksum.
        if built.read_bytes() != image.read_bytes() or sha.read_text() != expected:
            raise ValueError(f'Tree-sitter package asset does not match the clean rebuild: {image}. '
                             f'Run python3 native/tree-sitter/build.py --rid {rid} --rebuild before packing.')
        destination = snapshot / rid
    else:
        (work / fingerprint.name).write_text(cached_identity(expected))

    destination.mkdir(parents=True, exist_ok=True)
    (work / sha.name).write_text(expected)
    for name in (BINARY, sha.name):
        os.replace(work / name, destination / name)
    if snapshot is None:
        os.replace(work / fingerprint.name, destination / fingerprint.name)


def build(rids, offline, rebuild, snapshot):
    if platform.system() != 'Linux':
        raise RuntimeError('Tree-sitter package build requires Linux')

    lock = (HERE / 'sources.lock.json').read_bytes()
    manifest = json.loads(lock)
    for file, expected in manifest['queries'].items():
        check(ROOT / 'Bbt.OpenTui.TreeSitter' / 'Queries' / file, expected)

    (OUTPUT / 'sources').mkdir(parents=True, exist_ok=True)
    inputs = [lock, Path(__file__).read_bytes()]
    temporary_root = OUTPUT if snapshot is None else snapshot.parent
    temporary_root.mkdir(parents=True, exist_ok=True)

    with (OUTPUT / 'build.lock').open('w') as gate:
        fcntl.flock(gate, fcntl.LOCK_EX)
        # Keep temporary files on the destination filesystem for atomic publication.
        with tempfile.TemporaryDirectory(prefix='tree-sitter-build-', dir=temporary_root) as temp:
            work = Path(temp)
            staged = None if snapshot is None else work / 'snapshot'
            if staged is not None:
                staged.mkdir(mode=0o700)
            for rid in rids:
                prepare(rid, manifest['sources'], inputs, work / rid, offline, rebuild, staged)
            if staged is not None:
                if snapshot.exists():
                    raise FileExistsError(snapshot)
                staged.rename(snapshot)
                print(f'Tree-sitter package assets are byte-identical to the clean rebuilds; snapshot: {snapshot}', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rid', action='append', choices=TARGETS, help='Target RID; repeat for multiple assets (default: linux-x64)')
    parser.add_argument('--offline', action='store_true', help='Use only checksum-pinned cached source archives')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--rebuild', action='store_true', help='Ignore cached native output and build from locked sources')
    mode.add_argument('--pack-snapshot', type=Path, metavar='DIRECTORY',
                      help='Verify all selected assets against fresh offline builds and stage them in a new directory')
    args = parser.parse_args()
    rids = args.rid or ['linux-x64']
    if len(rids) != len(set(rids)):
        parser.error('each --rid must be specified only once')
    build(rids, args.offline, args.rebuild, args.pack_snapshot)
