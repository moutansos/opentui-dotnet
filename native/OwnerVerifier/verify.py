#!/usr/bin/env python3
"""Focused Context ownership gate, NOT full runtime/package compatibility.
Source-links production files; every executable uses the exact locked real library.
"""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent.parent


def run(args, **kwargs):
    print("+ " + " ".join(map(str, args)), flush=True)
    subprocess.run(list(map(str, args)), cwd=ROOT, check=True, **kwargs)


def main():
    os.environ.setdefault("NUGET_PACKAGES", "/tmp/opencode/opentui-abi-nuget")
    os.environ.setdefault("NUGET_HTTP_CACHE_PATH", "/tmp/opencode/opentui-abi-nuget-http")
    scratch = Path(tempfile.mkdtemp(prefix="opentui-owner-verification-", dir="/tmp/opencode"))
    success = False
    try:
        run(["python3", "native/AbiGenerator/generate.py", "--check"])
        run(["dotnet", "build", "native/OwnerVerifier", "-c", "Release", "--artifacts-path", scratch / "jit-build", "--output", scratch / "jit"])
        run([scratch / "jit/OwnerVerifier"], timeout=180)
        for name, options in [("trimmed-jit", ["-p:PublishTrimmed=true", "-p:PublishAot=false"]), ("nativeaot", ["-p:PublishAot=true"])]:
            output = scratch / name
            run(["dotnet", "publish", "native/OwnerVerifier", "-c", "Release", "-r", "linux-x64", "--self-contained", "true", "--artifacts-path", scratch / (name + "-build"), "--output", output, *options])
            run([output / "OwnerVerifier"], timeout=180)
        success = True
        print("Context ownership gate passed (NOT full runtime/package compatibility).")
    finally:
        if success:
            shutil.rmtree(scratch)  # Only this successful run's unique, owned scratch.
        else:
            print("Failure diagnostics retained: " + str(scratch))


if __name__ == "__main__":
    main()
