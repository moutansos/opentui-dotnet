"""Acquire only the pinned linux-x64 experiment; never touch production assets."""

import base64
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import urllib.request

COMMIT = "d4a2af24ba50636da5f222367f91746a1bf89644"
INTEGRITY = "N/uxyaPpWkCZlDXz3fgHMfMuj1L3IVZ/xZ4JifUc4NW9bwa/CYWFJ5J5jBoy2QsAIqoqo8/OD3iFpXR4o12mNQ=="
TARBALL = "https://registry.npmjs.org/@opentui/core-linux-x64/-/core-linux-x64-0.8.4.tgz"


def main():
    if len(sys.argv) != 3:
        sys.exit("usage: python3 acquire.py <pinned-upstream-checkout> <directory-under-/tmp/opencode>")
    source, destination = (Path(arg).resolve() for arg in sys.argv[1:])
    if not destination.is_relative_to(Path("/tmp/opencode")) or destination == Path("/tmp/opencode"):
        sys.exit("experiment artifacts must stay in a subdirectory of /tmp/opencode")
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=source, text=True).strip()
    if revision != COMMIT:
        sys.exit(f"wrong upstream revision: {revision}")
    header_path = "packages/native/include/opentui.h"
    source_header = subprocess.check_output(["git", "show", f"{COMMIT}:{header_path}"], cwd=source)
    if source_header != (source / header_path).read_bytes():
        sys.exit("upstream header has local modifications")

    with urllib.request.urlopen("https://registry.npmjs.org/@opentui%2fcore-linux-x64/0.8.4") as response:
        metadata = json.load(response)
    if (metadata["gitHead"] != COMMIT or metadata["dist"]["tarball"] != TARBALL
            or metadata["dist"]["integrity"] != "sha512-" + INTEGRITY):
        sys.exit("registry provenance differs from the pinned experiment")
    destination.mkdir(parents=True, exist_ok=True)
    archive_path = destination / "core-linux-x64-0.8.4.tgz"
    archive = archive_path.read_bytes() if archive_path.exists() else urllib.request.urlopen(TARBALL).read()
    if hashlib.sha512(archive).digest() != base64.b64decode(INTEGRITY):
        sys.exit(f"SHA-512 mismatch: {archive_path}; remove only this archive and retry")
    archive_path.write_bytes(archive)
    with tarfile.open(fileobj=io.BytesIO(archive), mode="r:gz") as package:
        header = package.extractfile("package/opentui.h").read()
        if header != source_header:
            sys.exit("published header is not byte-for-byte identical to the pinned source header")
        # Extract a fixed allowlist, never archive-controlled paths.
        for name in ("opentui.h", "libopentui.so", "package.json", "LICENSE", "LICENSE-FFMPEG", "FFMPEG-SOURCE.md"):
            (destination / name).write_bytes(package.extractfile("package/" + name).read())

    subprocess.run(["cc", "-std=c11", "-Wall", "-Wextra", "-Werror", "-fsyntax-only",
                    "-I", str(destination), str(Path(__file__).with_name("abi-check.c"))], check=True)
    evidence = {
        "version": "0.8.4", "gitHead": COMMIT, "tarball": TARBALL,
        "integrity": "sha512-" + INTEGRITY,
        "header_sha256": hashlib.sha256(header).hexdigest(),
        "library_sha256": hashlib.sha256((destination / "libopentui.so").read_bytes()).hexdigest(),
    }
    (destination / "acquisition.json").write_text(json.dumps(evidence, indent=2) + "\n")
    print(json.dumps(evidence, indent=2))
    print("PASS: matching source/package header, archive integrity, C record layouts")


if __name__ == "__main__":
    main()
