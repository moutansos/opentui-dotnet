"""Exercise the SDK pack targets with stale and concurrently replaced inputs."""

import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from build import WINDOWS_RID, binary_name


ROOT = Path(__file__).resolve().parents[2]
PROJECT = 'Bbt.OpenTui.TreeSitter'
DLL = PROJECT + '.dll'
PACKAGE_DLL = f'lib/net10.0/{DLL}'


def read_package(path, rids):
    paths = {rid: f'runtimes/{rid}/native/{binary_name(rid)}' for rid in rids}
    with zipfile.ZipFile(path) as package:
        if sorted(name for name in package.namelist() if name.startswith('runtimes/')) != sorted(paths.values()):
            raise RuntimeError(f'Unexpected Tree-sitter runtime paths in {path}')
        return {rid: package.read(name) for rid, name in paths.items()}, package.read(PACKAGE_DLL)


def run(root, *args, error=None):
    print('+ dotnet ' + ' '.join(args), flush=True)
    result = subprocess.run(['dotnet', *args], cwd=root, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=300)
    print(result.stdout, end='', flush=True)
    if error is not None:
        if result.returncode == 0 or error not in result.stdout:
            raise RuntimeError(f'Expected pack to fail with: {error}')
    else:
        result.check_returncode()


def verify():
    version = ET.parse(ROOT / PROJECT / f'{PROJECT}.csproj').findtext('.//Version')
    package_name = f'{PROJECT}.{version}.nupkg'
    selected = os.environ.get('TreeSitterRids') or (WINDOWS_RID if os.name == 'nt' else 'linux-x64')
    rids = [rid.strip() for rid in selected.split(';') if rid.strip()]
    prepared, _ = read_package(ROOT / '.build_output/packages' / package_name, rids)
    temp_root = None if os.name == 'nt' else Path('/tmp/opencode')
    if temp_root is not None:
        temp_root.mkdir(exist_ok=True)
    scratch = Path(tempfile.mkdtemp(prefix='opentui-tree-sitter-pack-', dir=temp_root))
    print(f'Tree-sitter pack regression workspace: {scratch}', flush=True)
    for directory in ('Bbt.OpenTui', PROJECT, 'native', '.build_output/native', '.build_output/tree-sitter/sources'):
        shutil.copytree(ROOT / directory, scratch / directory, ignore=shutil.ignore_patterns('bin', 'obj', '__pycache__'))
    source_sha = json.loads((ROOT / 'native/opentui.lock.json').read_bytes())['sourceSha256']
    source = Path('.build_output/cache') / f'{source_sha}.source'
    (scratch / source.parent).mkdir()
    shutil.copyfile(ROOT / source, scratch / source)
    for file in ('Directory.Build.props', 'Directory.Packages.props', 'global.json', 'README.md', 'LICENSE', 'MIGRATION-0.2.md'):
        shutil.copyfile(ROOT / file, scratch / file)

    runtime_root = scratch / '.build_output/tree-sitter'
    for rid, image in prepared.items():
        destination = runtime_root / rid
        destination.mkdir()
        library = binary_name(rid)
        (destination / library).write_bytes(image)
        (destination / (library + '.sha256')).write_text(hashlib.sha256(image).hexdigest())
    # Exercise the PE asset whenever it is selected, regardless of the RID order.
    changed_rid = WINDOWS_RID if WINDOWS_RID in rids else rids[-1]
    cached = runtime_root / changed_rid / binary_name(changed_rid)
    checksum = cached.with_name(cached.name + '.sha256')
    output = scratch / PROJECT / 'bin/Release/net10.0' / DLL

    def seed(image):
        cached.write_bytes(image)
        checksum.write_text(hashlib.sha256(image).hexdigest())

    # A normal build against the previous native bytes creates a stale managed
    # resource. Restore the reviewed library and backdate its sidecar so timestamp
    # checks alone cannot invalidate the old managed build.
    previous = prepared[changed_rid] + b'previous Tree-sitter native asset'
    seed(previous)
    run(scratch, 'build', PROJECT, '-c', 'Release')
    stale_assembly = output.read_bytes()
    run(scratch, 'pack', PROJECT, '-c', 'Release', '--no-build', '-o', 'forged-native-package',
        error='Tree-sitter package asset does not match the clean rebuild')
    if (scratch / 'forged-native-package' / package_name).exists():
        raise RuntimeError('--no-build must not package a native library with a forged sidecar')
    seed(prepared[changed_rid])
    os.utime(checksum, (946684800, 946684800))
    run(scratch, 'pack', PROJECT, '-c', 'Release', '--no-build', '-o', 'stale-package',
        error=f'Tree-sitter package DLL checksum does not match the verified native asset for {changed_rid}.')
    if (scratch / 'stale-package' / package_name).exists() or output.read_bytes() != stale_assembly:
        raise RuntimeError('--no-build must reject the stale DLL without rebuilding it or writing a package')

    run(scratch, 'pack', PROJECT, '-c', 'Release', '-o', 'incremental-package')
    native, assembly = read_package(scratch / 'incremental-package' / package_name, rids)
    if native != prepared or assembly == stale_assembly or assembly != output.read_bytes():
        raise RuntimeError('Incremental Pack failed to rebuild and package the correct DLL against the verified library')

    if len(rids) > 1:
        run(scratch, 'pack', PROJECT, '-c', 'Release', '--no-build', f'-p:TreeSitterRids={rids[0]}', '-o', 'mismatched-rids-package',
            error='Tree-sitter package DLL RID set does not match the verified native assets')
        if (scratch / 'mismatched-rids-package' / package_name).exists():
            raise RuntimeError('--no-build must not package an assembly claiming extra RIDs')

    # A separate process replaces both shared inputs under the native build lock
    # after the verification dependencies, but before NuGet archives the files.
    (scratch / 'replacement-native').write_bytes(previous)
    (scratch / 'replacement.sha256').write_text(hashlib.sha256(previous).hexdigest())
    (scratch / 'replacement.dll').write_bytes(stale_assembly)
    (scratch / 'replace-pack-inputs.py').write_text(f'''import sys
from pathlib import Path
root = Path(__file__).parent
sys.path.insert(0, str(root / 'native/tree-sitter'))
from build import build_lock
with build_lock(root / '.build_output/tree-sitter/build.lock'):
    (root / 'replacement-native').replace(root / {str(cached.relative_to(scratch))!r})
    (root / 'replacement.sha256').replace(root / {str(checksum.relative_to(scratch))!r})
    (root / 'replacement.dll').replace(root / {str(output.relative_to(scratch))!r})
print('Replaced shared Tree-sitter native library, checksum and managed DLL before NuGet archive creation.')
''')
    (scratch / 'Directory.Build.targets').write_text(f'''<Project>
  <Target Name="ReplaceTreeSitterPackInputs" BeforeTargets="GenerateNuspec" Condition="'$(MSBuildProjectName)' == '{PROJECT}'">
    <Exec Command="&quot;$(TreeSitterPython)&quot; &quot;$(MSBuildThisFileDirectory)replace-pack-inputs.py&quot;" />
  </Target>
</Project>
''')
    run(scratch, 'pack', PROJECT, '-c', 'Release', '--no-build', '-o', 'interleaved-package')
    if (cached.read_bytes() != previous or output.read_bytes() != stale_assembly
            or read_package(scratch / 'interleaved-package' / package_name, rids) != (native, assembly)):
        raise RuntimeError('Pack did not archive the verified private snapshot after the controlled replacement')
    print('Tree-sitter pack regressions passed: forged and stale inputs rejected, incremental pack repaired, interleaved pack archived the verified assets and DLL.')


if __name__ == '__main__':
    verify()
