#!/usr/bin/env python3
"""Production scene-node slice only; not the full legacy assembly or #104 cutover."""
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def run(*args):
    print("+ " + " ".join(map(str, args)), flush=True)
    subprocess.run(args, cwd=ROOT, check=True, timeout=420)


def main():
    scratch = Path(tempfile.mkdtemp(prefix="opentui-scene-verification-", dir="/tmp/opencode"))
    success = False
    try:
        run("python3", "native/AbiGenerator/generate.py", "--check")
        for mode, command, options in [
            ("jit", "build", []),
            ("trimmed-jit", "publish", ["-r", "linux-x64", "--self-contained", "true", "-p:PublishTrimmed=true", "-p:PublishAot=false"]),
            ("nativeaot", "publish", ["-r", "linux-x64", "--self-contained", "true", "-p:PublishAot=true"]),
        ]:
            output = scratch / mode
            run("dotnet", command, "native/SceneVerifier", "-c", "Release", "--artifacts-path", scratch / (mode + "-build"), "--output", output, *options)
            run(output / "SceneVerifier", "--report")
            run("python3", "native/verify-headless.py", output / "SceneVerifier")
        success = True
        print("Native scene node contract JIT/trim/AOT passed (NOT full library compatibility).")
    finally:
        if success:
            shutil.rmtree(scratch)  # Only this successful run's uniquely owned scratch.
        else:
            print(f"Failure diagnostics retained: {scratch}")


if __name__ == "__main__":
    main()
