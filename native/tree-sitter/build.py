"""Prepare checksum-pinned Tree-sitter assets for selected RIDs."""

import argparse
from contextlib import ExitStack, contextmanager
import errno
import hashlib
import json
import os
import platform
from pathlib import Path
import re
import shutil
import struct
import subprocess
import tarfile
import tempfile
import time
import urllib.request


HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
OUTPUT = ROOT / '.build_output/tree-sitter'
ELF_TARGETS = {
    'linux-x64': ('Advanced Micro Devices X86-64', {'libc.so.6'}),
    'linux-musl-x64': ('Advanced Micro Devices X86-64', {'libc.so', 'libc.musl-x86_64.so.1'}),
    'linux-arm64': ('AArch64', {'libc.so.6'}),
    'linux-musl-arm64': ('AArch64', {'libc.so', 'libc.musl-aarch64.so.1'}),
}
WINDOWS_RID = 'win-x64'
TARGETS = (*ELF_TARGETS, WINDOWS_RID)
GRAMMAR_EXPORTS = {'tree_sitter_javascript', 'tree_sitter_typescript', 'tree_sitter_tsx',
                   'tree_sitter_markdown', 'tree_sitter_markdown_inline', 'tree_sitter_zig'}
WINDOWS_IMPORTS = {'kernel32.dll'} | {f'api-ms-win-crt-{component}-l1-1-0.dll'
                                    for component in ('heap', 'math', 'runtime', 'stdio', 'string')}


def binary_name(rid):
    return 'bbt-opentui-tree-sitter.dll' if rid == WINDOWS_RID else 'libbbt-opentui-tree-sitter.so'


@contextmanager
def build_lock(path):
    with path.open('a+b') as gate:
        if os.name == 'nt':
            import msvcrt

            gate.seek(0)
            while True:
                try:
                    msvcrt.locking(gate.fileno(), msvcrt.LK_NBLCK, 1)
                    break
                except OSError as error:
                    if error.errno != errno.EACCES:
                        raise
                    time.sleep(0.1)
        else:
            import fcntl

            fcntl.flock(gate, fcntl.LOCK_EX)
        yield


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


def windows_exports(header):
    api = re.sub(r'/\*.*?\*/|//[^\n]*', '', header.read_text(encoding='utf-8'), flags=re.S)
    # These entry points only exist when built with Wasmtime, which we do not embed.
    wasm_only = {'ts_wasm_store_new', 'ts_wasm_store_load_language', 'ts_wasm_store_language_count'}
    return set(re.findall(r'\b(ts_\w+)\s*\(', api)) - wasm_only | GRAMMAR_EXPORTS


def compile_native(compiler, rid, pins, work, offline):
    inputs = {name: source(name, pin, work, offline) for name, pin in pins.items()}
    core = inputs['tree-sitter'] / 'lib'
    typescript = inputs['tree-sitter-typescript']
    markdown = inputs['tree-sitter-markdown']
    grammars = [inputs['tree-sitter-javascript'], typescript / 'typescript', typescript / 'tsx',
                markdown / 'tree-sitter-markdown', markdown / 'tree-sitter-markdown-inline',
                inputs['tree-sitter-zig']]
    # __FILE__ in C assertions survives stripping. Keep it relative to a stable
    # source prefix even when the checkout and extraction directories change.
    flags = ['-std=c11', '-O2', '-fvisibility=hidden',
             f'-ffile-prefix-map={work}=/usr/src/bbt-opentui-tree-sitter', '-Werror=date-time']
    if rid != WINDOWS_RID:
        flags += ['-D_DEFAULT_SOURCE', '-D_POSIX_C_SOURCE=200112L', '-fPIC']
    obj = work / 'core.o'
    # Match the upstream include paths so Unicode headers come from the pinned source.
    subprocess.run([*compiler, *flags, '-I', core / 'src', '-I', core / 'include',
                    '-c', core / 'src/lib.c', '-o', obj], check=True)
    objects = [obj]
    for grammar in grammars:
        src = grammar / 'src'
        for file in ('parser.c', 'scanner.c'):
            if not (src / file).is_file():
                continue
            obj = work / f'{len(objects)}.o'
            subprocess.run([*compiler, *flags, '-I', src, '-c', src / file, '-o', obj], check=True)
            objects.append(obj)

    # Export the public C API and language entry points; hide the scanner implementation symbols.
    image = work / binary_name(rid)
    expected_exports = None
    if rid == WINDOWS_RID:
        expected_exports = windows_exports(core / 'include/tree_sitter/api.h')
        exports = work / 'exports.def'
        exports.write_text('EXPORTS\n' + '\n'.join(sorted(expected_exports)) + '\n', encoding='ascii', newline='\n')
        linker = ['-s', '-O2', exports]
    else:
        exports = work / 'exports.map'
        exports.write_text('{ global: ts_*; ' + '; '.join(sorted(GRAMMAR_EXPORTS)) + '; local: *; };\n')
        linker = ['-Wl,-z,defs', '-Wl,-Bsymbolic-functions', '-Wl,--strip-all', '-Wl,--version-script=' + str(exports)]
    env = {**os.environ, 'SOURCE_DATE_EPOCH': '0'} if rid == WINDOWS_RID else None
    subprocess.run([*compiler, '-shared', *linker, *objects, '-o', image], check=True, env=env)
    return image, expected_exports


def check_target(image, rid, expected_exports=None):
    if rid == WINDOWS_RID:
        check_windows(image, expected_exports)
        return
    machine, allowed = ELF_TARGETS[rid]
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


def check_windows(image, expected_exports):
    data = image.read_bytes()

    def require(condition, reason):
        if not condition:
            raise ValueError(f'Tree-sitter PE does not match {WINDOWS_RID}: {image} ({reason}).')

    def unpack(fmt, offset):
        require(offset >= 0 and offset + struct.calcsize(fmt) <= len(data), 'truncated PE')
        return struct.unpack_from(fmt, data, offset)

    require(data[:2] == b'MZ', 'missing DOS header')
    pe, = unpack('<I', 0x3c)
    require(data[pe:pe + 4] == b'PE\0\0', 'missing PE signature')
    machine, section_count, timestamp, _, _, optional_size, flags = unpack('<HHIIIHH', pe + 4)
    optional = pe + 24
    magic, = unpack('<H', optional)
    require(machine == 0x8664 and magic == 0x20b and flags & 0x2002 == 0x2002, 'expected AMD64 PE32+ DLL')
    directories, = unpack('<I', optional + 108)
    require(directories >= 16 and optional_size >= 240, 'missing PE directories')
    export_rva, export_size, import_rva, import_size = unpack('<IIII', optional + 112)
    require(not any(unpack('<IIII', optional + 112 + 13 * 8)), 'unexpected delay imports or CLR directory')

    sections = [unpack('<8xIIII12xI', optional + optional_size + 40 * i) for i in range(section_count)]

    def locate(rva, length, executable=False):
        for virtual_size, address, size, offset, attributes in sections:
            relative = rva - address
            if 0 <= relative and relative + length <= min(virtual_size, size):
                require(offset + size <= len(data), 'truncated section')
                require(not executable or attributes & 0x20000000, 'non-code export')
                return offset + relative, offset + min(virtual_size, size)
        require(False, f'invalid RVA {rva:#x}')

    def name(rva):
        start, end = locate(rva, 1)
        null = data.find(b'\0', start, end)
        require(null > start, 'invalid PE name')
        return data[start:null].decode('ascii')

    if timestamp:
        # LLD /Brepro replaces the timestamp with a hash and adds an IMAGE_DEBUG_TYPE_REPRO record.
        debug_rva, debug_size = unpack('<II', optional + 112 + 6 * 8)
        require(debug_size > 0 and debug_size % 28 == 0, 'nonreproducible PE timestamp')
        start, _ = locate(debug_rva, debug_size)
        require(any(unpack('<I', offset + 12)[0] == 16 for offset in range(start, start + debug_size, 28)),
                'nonreproducible PE timestamp')

    imports = set()
    require(import_size >= 20, 'missing import table')
    start, _ = locate(import_rva, import_size)
    for offset in range(start, start + import_size - 19, 20):
        descriptor = unpack('<IIIII', offset)
        if not any(descriptor):
            break
        imports.add(name(descriptor[3]).lower())
    else:
        require(False, 'unterminated import table')
    # Zig's MinGW CRT uses Windows system DLLs only; no bundled VC or MinGW redistributables.
    require(imports == WINDOWS_IMPORTS, f'unexpected imports: {sorted(imports)}')

    require(export_size >= 40, 'missing export table')
    start, _ = locate(export_rva, export_size)
    image_name, _, functions, names, address_rva, name_rva, ordinal_rva = unpack('<12xIIIIIII', start)
    require(name(image_name) == image.name and functions == names and names > 0, 'invalid export table')
    addresses, _ = locate(address_rva, functions * 4)
    names_offset, _ = locate(name_rva, names * 4)
    ordinals, _ = locate(ordinal_rva, names * 2)
    exports = set()
    seen_ordinals = set()
    for i in range(names):
        ordinal, = unpack('<H', ordinals + 2 * i)
        require(ordinal < functions and ordinal not in seen_ordinals, 'invalid export ordinal')
        seen_ordinals.add(ordinal)
        address, = unpack('<I', addresses + 4 * ordinal)
        require(not export_rva <= address < export_rva + export_size, 'forwarded export')
        locate(address, 1, executable=True)
        symbol, = unpack('<I', names_offset + 4 * i)
        exports.add(name(symbol))
    require(len(exports) == names and GRAMMAR_EXPORTS <= exports
            and all(symbol.startswith('ts_') for symbol in exports - GRAMMAR_EXPORTS), 'unexpected export table')
    if expected_exports is not None:
        require(exports == expected_exports,
                f'missing exports: {sorted(expected_exports - exports)}; extra exports: {sorted(exports - expected_exports)}')


def select_compiler(rid):
    target_variable = 'TREE_SITTER_CC_' + rid.upper().replace('-', '_')
    command = os.environ.get(target_variable)
    if not command:
        command = 'zig' if rid == WINDOWS_RID else os.environ.get('TREE_SITTER_CC') or os.environ.get('CC') or 'cc'
    compiler = shutil.which(command)
    if compiler is None:
        raise FileNotFoundError(f'Tree-sitter compiler not found for {rid}: {command} ({target_variable})')
    # Retain the invocation name: the same executable can act as different compiler drivers.
    path = os.path.abspath(compiler)
    return [path, 'cc', '-target', 'x86_64-windows-gnu'] if rid == WINDOWS_RID else [path]


def prepare(rid, pins, inputs, work, offline, rebuild, snapshot):
    compiler = select_compiler(rid)
    compiler_version = subprocess.check_output([*compiler, '--version'], env={**os.environ, 'LC_ALL': 'C'})
    build_id = hashlib.sha256(b'\0'.join([rid.encode(), *map(os.fsencode, compiler), digest(Path(compiler[0])).encode(),
                                          compiler_version, *inputs])).hexdigest()
    destination = OUTPUT / rid
    image = destination / binary_name(rid)
    sha = image.with_name(image.name + '.sha256')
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
    built, expected_exports = compile_native(compiler, rid, pins, work, offline or snapshot is not None)
    check_target(built, rid, expected_exports)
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
    for name in (image.name, sha.name):
        if snapshot is None:
            os.replace(work / name, destination / name)
        else:
            shutil.copyfile(work / name, destination / name)
    if snapshot is None:
        os.replace(work / fingerprint.name, destination / fingerprint.name)


def build(rids, offline, rebuild, snapshot):
    if platform.system() != 'Linux' and (os.name != 'nt' or any(rid != WINDOWS_RID for rid in rids)):
        raise RuntimeError('Tree-sitter package builds require Linux, or Windows for win-x64 only')

    lock = (HERE / 'sources.lock.json').read_bytes()
    manifest = json.loads(lock)
    for file, expected in manifest['queries'].items():
        check(ROOT / 'Bbt.OpenTui.TreeSitter' / 'Queries' / file, expected)

    (OUTPUT / 'sources').mkdir(parents=True, exist_ok=True)
    inputs = [lock, Path(__file__).read_bytes()]

    with build_lock(OUTPUT / 'build.lock'), ExitStack() as scratch:
        # Keep source extraction paths short on Windows, even for a deeply nested pack directory.
        work = Path(scratch.enter_context(tempfile.TemporaryDirectory(prefix='build-', dir=OUTPUT)))
        staged = None
        if snapshot is not None:
            # Stage on the snapshot filesystem so publication is atomic even across drives.
            snapshot.parent.mkdir(parents=True, exist_ok=True)
            pack = Path(scratch.enter_context(tempfile.TemporaryDirectory(prefix='stage-', dir=snapshot.parent)))
            staged = pack / 'snapshot'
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
    default_rid = WINDOWS_RID if os.name == 'nt' else 'linux-x64'
    parser.add_argument('--rid', action='append', choices=TARGETS, help=f'Target RID; repeat for multiple assets (default: {default_rid})')
    parser.add_argument('--offline', action='store_true', help='Use only checksum-pinned cached source archives')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--rebuild', action='store_true', help='Ignore cached native output and build from locked sources')
    mode.add_argument('--pack-snapshot', type=Path, metavar='DIRECTORY',
                      help='Verify all selected assets against fresh offline builds and stage them in a new directory')
    args = parser.parse_args()
    rids = args.rid or [default_rid]
    if len(rids) != len(set(rids)):
        parser.error('each --rid must be specified only once')
    build(rids, args.offline, args.rebuild, args.pack_snapshot)
