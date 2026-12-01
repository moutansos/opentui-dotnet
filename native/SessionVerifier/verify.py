#!/usr/bin/env python3
"""Production Session/output contract only; not the broken legacy package or #104 cutover."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent.parent


def run(args, **kwargs):
    print("+ " + " ".join(map(str, args)), flush=True)
    subprocess.run(list(map(str, args)), cwd=ROOT, check=True, **kwargs)


def exercise(output, scratch, name):
    run([output / "SessionVerifier", "--report"], timeout=180)
    run(["python3", "native/SessionVerifier/verify-clipboard.py", output / "SessionVerifier"], timeout=180)
    run(["python3", "native/verify-headless.py", output / "SessionVerifier"], timeout=180)
    run(["python3", "native/SessionVerifier/verify-input-isolation.py", output / "SessionVerifier"], timeout=180)
    run(["python3", "native/SessionVerifier/verify-pty.py", output / "SessionVerifier", scratch / (name + "-pty")], timeout=180)


def main():
    os.environ.setdefault("NUGET_PACKAGES", "/tmp/opencode/opentui-abi-nuget")
    os.environ.setdefault("NUGET_HTTP_CACHE_PATH", "/tmp/opencode/opentui-abi-nuget-http")
    scratch = Path(tempfile.mkdtemp(prefix="opentui-session-verification-", dir="/tmp/opencode"))
    success = False
    try:
        run(["python3", "native/AbiGenerator/generate.py", "--check"])
        run(["dotnet", "build", "native/SessionVerifier", "-c", "Release", "--artifacts-path", scratch / "jit-build", "--output", scratch / "jit"])
        exercise(scratch / "jit", scratch, "jit")
        for name, options in [("trimmed-jit", ["-p:PublishTrimmed=true", "-p:PublishAot=false"]), ("nativeaot", ["-p:PublishAot=true"])]:
            output = scratch / name
            run(["dotnet", "publish", "native/SessionVerifier", "-c", "Release", "-r", "linux-x64", "--self-contained", "true", "--artifacts-path", scratch / (name + "-build"), "--output", output, *options])
            exercise(output, scratch, name)
        success = True
        print("Production Session contract JIT/trim/AOT + unchanged headless isolation + real PTY passed (NOT full library compatibility).")
    finally:
        if success:
            shutil.rmtree(scratch)  # Only this successful run's unique owned scratch.
        else:
            print("Failure diagnostics retained: " + str(scratch))


if __name__ == "__main__":
    main()
