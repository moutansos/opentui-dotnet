#!/usr/bin/env python3
"""Production Context text/edit contracts (not the full cutover gate)."""
from pathlib import Path
import os
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def run(*args, env=None):
    print("+ " + " ".join(map(str, args)), flush=True)
    subprocess.run(args, cwd=ROOT, check=True, timeout=420, env=env)


def main():
    scratch = Path(tempfile.mkdtemp(prefix="opentui-text-verification-", dir="/tmp/opencode"))
    success = False
    try:
        run("python3", "native/AbiGenerator/generate.py", "--check")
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
