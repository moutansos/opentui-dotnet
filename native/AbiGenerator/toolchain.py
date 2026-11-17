#!/usr/bin/env python3
"""Explicit, checksum-pinned frontend installation. Never runs during a build."""
import hashlib
from pathlib import Path
import urllib.request
import zipfile

PACKAGE = "libclang.runtime.linux-x64"
VERSION = "18.1.3.2"
SHA256 = "19258e33c2e785c59e6aec7d9851938a4e2c0c4ff27d2a878f43a890c2c2d34e"
LIBRARY_SHA256 = "e837f01f74f2306a2904394c4641bc64c4ad93a1426e5f7226995030f9f2ce09"
ROOT = Path("/tmp/opencode/opentui-abi-toolchain")
LIBRARY = ROOT / "runtimes/linux-x64/native/libclang.so"


def main():
    ROOT.mkdir(parents=True, exist_ok=True)
    package = ROOT / f"{PACKAGE}.{VERSION}.nupkg"
    if not package.exists():
        with urllib.request.urlopen(f"https://api.nuget.org/v3-flatcontainer/{PACKAGE}/{VERSION}/{package.name}") as response:
            data = response.read()
    else:
        data = package.read_bytes()
    if hashlib.sha256(data).hexdigest() != SHA256:
        raise SystemExit("Pinned libclang NuGet checksum mismatch")
    package.write_bytes(data)
    with zipfile.ZipFile(package) as archive:
        binary = archive.read("runtimes/linux-x64/native/libclang.so")
    LIBRARY.parent.mkdir(parents=True, exist_ok=True)
    LIBRARY.write_bytes(binary)
    print("Installed pinned frontend: " + str(LIBRARY))


if __name__ == "__main__":
    main()
