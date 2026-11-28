#!/usr/bin/env python3
"""Production Context text/edit contracts (not the full cutover gate)."""
import hashlib
import json
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def run(*args, env=None):
    print("+ " + " ".join(map(str, args)), flush=True)
    subprocess.run(args, cwd=ROOT, check=True, timeout=420, env=env)


def verify_empty_replacement(scratch):
    lock = json.loads((ROOT / "native/opentui.lock.json").read_text())
    if (lock["version"], lock["abiVersion"]) != ("0.8.4", 2):
        raise RuntimeError("Reaudit the Context allocator before changing the empty replacement probe's pin")
    asset = lock["artifacts"]["linux-x64"]
    stage = ROOT / ".build_output/native/0.8.4/linux-x64"
    # Restore verifies the staged files; generate.py --check verifies the header.
    # Verify the exact copy the C subprocess is about to load as well (no managed loader).
    library = scratch / asset["filename"]
    shutil.copyfile(stage / asset["filename"], library)
    if library.stat().st_size != asset["bytes"] or hashlib.sha256(library.read_bytes()).hexdigest() != asset["sha256"]:
        raise RuntimeError("Locked OpenTUI library length/checksum mismatch")

    normal, control = scratch / "empty-replacement", scratch / "retain-free-control"
    for exe, flags in [(normal, []), (control, ["-DRETAIN_FREE"])]:
        run(os.environ.get("CC", "cc"), "-std=c11", "-O2", "-Wall", "-Wextra", "-Werror",
            *flags, "-I", stage, "native/TextVerifier/empty-replacement.c", library,
            "-Wl,-rpath,$ORIGIN", "-o", exe)

    # No host preloads, allocator tuning or managed runtime in the sampled process.
    # Excluding glibc's tcache keeps already-freed cached chunks out of uordblks.
    env = {"LC_ALL": "C", "GLIBC_TUNABLES": "glibc.malloc.tcache_count=0"}
    for path in ["plain", "zero-chunks", "empty-chunk"]:
        run(normal, path, env=env)
        print(f"+ {control} {path} (must fail the retained-growth check)", flush=True)
        result = subprocess.run([control, path], cwd=ROOT, env=env, text=True,
                                capture_output=True, timeout=420)
        if result.returncode != 3 or f"{path}: retained allocation growth" not in result.stderr:
            raise RuntimeError(f"Retain-free control did not fail for allocation growth (exit {result.returncode}):\n"
                               f"{result.stdout}{result.stderr}")
        print(result.stderr.strip(), flush=True)


def main():
    scratch = Path(tempfile.mkdtemp(prefix="opentui-text-verification-", dir="/tmp/opencode"))
    success = False
    try:
        run("python3", "native/AbiGenerator/generate.py", "--check")
        verify_empty_replacement(scratch)
        for mode, command, options in [
            ("jit", "build", []),
            ("trimmed-jit", "publish", ["-r", "linux-x64", "--self-contained", "true", "-p:PublishTrimmed=true", "-p:PublishAot=false"]),
            ("nativeaot", "publish", ["-r", "linux-x64", "--self-contained", "true", "-p:PublishAot=true"]),
        ]:
            output = scratch / mode
            run("dotnet", command, "native/TextVerifier", "-c", "Release",
                "--artifacts-path", scratch / (mode + "-build"), "--output", output, *options)
            env = {**os.environ, "TMPDIR": str(scratch)}
            run(output / "TextVerifier", "--report", env=env)
            run("python3", "native/verify-headless.py", output / "TextVerifier", env=env)
        success = True
        print("Native Context text contract JIT/trim/AOT passed (NOT full library compatibility).")
    finally:
        if success:
            shutil.rmtree(scratch)  # Only this successful run's newly allocated scratch.
        else:
            print(f"Failure diagnostics retained: {scratch}")


if __name__ == "__main__":
    main()
