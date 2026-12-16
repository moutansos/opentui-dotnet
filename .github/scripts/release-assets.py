#!/usr/bin/env python3
"""Stage, verify and describe the assets of one public release.

Publication must stop when the corresponding-source bundle is missing or does
not match the committed native lock and manifest (native/SOURCE-RELINK.md).
"""
import argparse
import hashlib
import json
import re
import shutil
import sys
import tarfile
import zipfile
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[2]
SOLUTION = ROOT / 'Bbt.OpenTui.slnx'
CORE_ID = 'Bbt.OpenTui'
SUMS = 'SHA256SUMS'
# Committed files published as release assets, by asset name.
COMMITTED = {
    'opentui.lock.json': 'native/opentui.lock.json',
    'SOURCE-BUNDLE.json': 'native/SOURCE-BUNDLE.json',
    'SOURCE-RELINK.md': 'native/SOURCE-RELINK.md',
    'MIGRATION-0.2.md': 'MIGRATION-0.2.md',
}
# Committed files the core package must carry byte for byte.
CORE_MEMBERS = {
    'native/opentui.lock.json': 'native/opentui.lock.json',
    'native/SOURCE-BUNDLE.json': 'native/SOURCE-BUNDLE.json',
    'native/SOURCE-RELINK.md': 'native/SOURCE-RELINK.md',
    'MIGRATION-0.2.md': 'MIGRATION-0.2.md',
    'README.md': 'README.md',
}
VERSION = re.compile(r'^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')


class ReleaseError(Exception):
    pass


def require(condition, message):
    if not condition:
        raise ReleaseError(message)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def check_record(data, record, what):
    require(len(data) == record['bytes'] and sha256(data) == record['sha256'],
            f'{what}: expected {record["bytes"]} bytes / {record["sha256"]}, got {len(data)} bytes / {sha256(data)}')


def committed(path):
    return (ROOT / path).read_bytes()


def lock():
    return json.loads(committed('native/opentui.lock.json'))


def packages():
    """Return {package id: version} for every packable project in the solution."""
    result = {}
    for project in ElementTree.parse(SOLUTION).getroot().iter('Project'):
        path = ROOT / project.get('Path')
        root = ElementTree.parse(path).getroot()
        def value(name):
            return next((element.text for element in root.iter(name) if element.text), None)
        if (value('IsPackable') or 'true').lower() == 'false':
            continue
        package = value('PackageId') or path.stem
        result[package] = value('Version')
    require(CORE_ID in result, f'{CORE_ID} is not packable in {SOLUTION.name}')
    return result


def check_version(version):
    require(VERSION.fullmatch(version), f'Release tags must be v<semver>, got version {version!r}')
    mismatched = {package: found for package, found in packages().items() if found != version}
    require(not mismatched, f'Project versions differ from release {version}: '
            + ', '.join(f'{package}={found}' for package, found in sorted(mismatched.items())))


def nuspec(archive):
    names = [name for name in archive.namelist() if '/' not in name and name.endswith('.nuspec')]
    require(len(names) == 1, f'{archive.filename}: expected one root nuspec, found {names}')
    metadata = ElementTree.fromstring(archive.read(names[0])).find('{*}metadata')
    require(metadata is not None, f'{archive.filename}: nuspec has no metadata')
    return metadata


def verify_package(path, package, version, commit):
    with zipfile.ZipFile(path) as archive:
        metadata = nuspec(archive)
        require(metadata.findtext('{*}id') == package and metadata.findtext('{*}version') == version,
                f'{path.name}: nuspec identity is {metadata.findtext("{*}id")} {metadata.findtext("{*}version")}')
        repository = metadata.find('{*}repository')
        require(repository is not None and repository.get('commit') == commit,
                f'{path.name}: nuspec repository commit is not {commit}')
        if package != CORE_ID:
            return
        names = set(archive.namelist())
        for member, source in CORE_MEMBERS.items():
            require(member in names and archive.read(member) == committed(source),
                    f'{path.name}: {member} differs from the committed {source}')
        readme = archive.read('README.md').decode()
        require(f'/releases/tag/v{version}' in readme,
                f'{path.name}: README.md must link to the v{version} release and its corresponding source')


def verify_bundle(path, manifest):
    record = manifest['sourceBundle']
    check_record(path.read_bytes(), record, path.name)
    bundle = json.loads(committed('native/SOURCE-BUNDLE.json'))
    require(bundle['bundleFilename'] == record['filename'] and bundle['sourceCommit'] == manifest['sourceCommit'],
            'SOURCE-BUNDLE.json does not describe the locked bundle')
    check_record(committed('native/SOURCE-BUNDLE.json'), record['manifest'], 'native/SOURCE-BUNDLE.json')
    check_record(committed('native/SOURCE-RELINK.md'), record['guide'], 'native/SOURCE-RELINK.md')
    entries = {entry['filename']: entry for entry in bundle['entries']}
    with tarfile.open(path) as archive:
        members = {member.name: member for member in archive.getmembers()}
        require(set(members) == set(entries) | {'SOURCE-BUNDLE.json'},
                f'{path.name}: members {sorted(members)} differ from SOURCE-BUNDLE.json')
        for name, member in members.items():
            require(member.isfile(), f'{path.name}: {name} is not a regular file')
            data = archive.extractfile(member).read()
            if name == 'SOURCE-BUNDLE.json':
                require(data == committed('native/SOURCE-BUNDLE.json'), f'{path.name}: embedded manifest differs')
            else:
                check_record(data, entries[name], f'{path.name}: {name}')
        require(archive.extractfile(members['SOURCE-RELINK.md']).read() == committed('native/SOURCE-RELINK.md'),
                f'{path.name}: embedded SOURCE-RELINK.md differs from the committed guide')


def expected_assets(version):
    manifest = lock()
    names = {f'{package}.{version}.nupkg' for package in packages()}
    names |= set(COMMITTED) | {manifest['sourceBundle']['filename']}
    return names


def verify(directory, version, commit, require_sums=True):
    check_version(version)
    manifest = lock()
    present = {path.name for path in directory.iterdir()}
    expected = expected_assets(version)
    require(present - {SUMS} == expected, f'Release assets differ. Missing: {sorted(expected - present)}; '
            f'unexpected: {sorted(present - expected - {SUMS})}')
    bundle = directory / manifest['sourceBundle']['filename']
    require(bundle.is_file(), f'Corresponding-source bundle is absent: {bundle.name}')
    verify_bundle(bundle, manifest)
    for name, source in COMMITTED.items():
        require((directory / name).read_bytes() == committed(source), f'{name} differs from the committed {source}')
    for package in packages():
        verify_package(directory / f'{package}.{version}.nupkg', package, version, commit)
    if require_sums:
        require(SUMS in present, f'{SUMS} is missing')
        listed = {}
        for line in (directory / SUMS).read_text().splitlines():
            digest, name = line.split('  ', 1)
            listed[name] = digest
        require(set(listed) == expected, f'{SUMS} does not list exactly the release assets')
        for name, digest in listed.items():
            require(sha256((directory / name).read_bytes()) == digest, f'{SUMS} mismatch for {name}')


def stage(directory, version, commit):
    require(not directory.exists() or not any(directory.iterdir()), f'{directory} must be empty')
    directory.mkdir(parents=True, exist_ok=True)
    manifest = lock()
    for package in packages():
        name = f'{package}.{version}.nupkg'
        source = ROOT / '.build_output/packages' / name
        require(source.is_file(), f'Package was not built: {source}')
        shutil.copyfile(source, directory / name)
    bundle = ROOT / '.build_output/source' / manifest['sourceBundle']['filename']
    require(bundle.is_file(), f'Corresponding-source bundle is absent: {bundle}')
    shutil.copyfile(bundle, directory / bundle.name)
    for name, source in COMMITTED.items():
        shutil.copyfile(ROOT / source, directory / name)
    verify(directory, version, commit, require_sums=False)
    lines = [f'{sha256((directory / name).read_bytes())}  {name}' for name in sorted(expected_assets(version))]
    (directory / SUMS).write_text('\n'.join(lines) + '\n')
    verify(directory, version, commit)


def notes(version, repository):
    manifest = lock()
    record = manifest['sourceBundle']
    tag = f'v{version}'
    download = f'https://github.com/{repository}/releases/download/{tag}'
    rows = '\n'.join(f'| [`{package}`](https://www.nuget.org/packages/{package}/{version}) | `{package}.{version}.nupkg` |'
                     for package in sorted(packages()))
    return f"""Matched managed packages for OpenTUI **{manifest['version']}**, commit
`{manifest['sourceCommit']}`, checked Context ABI **{manifest['abiVersion']}**.
Upgrading from 0.1? Read [MIGRATION-0.2.md]({download}/MIGRATION-0.2.md).

## Corresponding source

The native libraries in `{CORE_ID}` statically include FFmpeg (LGPL-2.1-or-later)
and zlib. The complete corresponding source for those binaries is an asset of
this release:

- [{record['filename']}]({download}/{record['filename']}) ({record['bytes']:,} bytes, SHA-256 `{record['sha256']}`)
- [SOURCE-RELINK.md]({download}/SOURCE-RELINK.md): bundle contents and how to rebuild and relink a modified library
- [SOURCE-BUNDLE.json]({download}/SOURCE-BUNDLE.json) and [opentui.lock.json]({download}/opentui.lock.json): member and native checksums

`Bbt.OpenTui.Fonts.CFonts` is MIT AND GPL-3.0-or-later. Its complete source is
this tag's `Bbt.OpenTui.Fonts.CFonts/` directory.

## Packages

| nuget.org | Release asset |
| --- | --- |
{rows}

Use the same version of every `Bbt.OpenTui` package. Check downloaded assets with
`sha256sum --check {SUMS}`.
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    check = commands.add_parser('check-version', help='require every packable project to use the release version')
    check.add_argument('--version', required=True)
    for name in ('stage', 'verify'):
        command = commands.add_parser(name)
        command.add_argument('--version', required=True)
        command.add_argument('--commit', required=True)
        command.add_argument('--dir', required=True, type=Path)
    describe = commands.add_parser('notes', help='print the release notes')
    describe.add_argument('--version', required=True)
    describe.add_argument('--repository', required=True)
    args = parser.parse_args()
    try:
        if args.command == 'check-version':
            check_version(args.version)
        elif args.command == 'stage':
            stage(args.dir, args.version, args.commit)
            print(f'Staged and verified release {args.version} in {args.dir}')
        elif args.command == 'verify':
            verify(args.dir, args.version, args.commit)
            print(f'Verified release {args.version} assets in {args.dir}')
        else:
            sys.stdout.write(notes(args.version, args.repository))
    except (ReleaseError, OSError, KeyError, ValueError, tarfile.TarError, zipfile.BadZipFile) as error:
        print(f'::error::{error}', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
