#!/usr/bin/env python3
"""ABI-only gate: compiler model, actual linked production types/loader, JIT/trim/AOT.
All large outputs live in a unique /tmp/opencode tree; retain failures for diagnosis.
"""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent.parent


def run(args, **kwargs):
    print("+ " + " ".join(map(str, args)), flush=True)
    subprocess.run(list(map(str, args)), cwd=ROOT, check=True, **kwargs)


def loader_tests(scratch):
    original = json.loads((ROOT / "native/opentui.lock.json").read_text())
    for name, version, message, trust_fixture in [
        ("wrong-abi", 99, "generated bindings require 2, native returned 99", True),
        ("missing-export", 2, "Pinned native asset lacks", True),
        ("wrong-hash", 2, "OpenTUI checksum mismatch", False),
    ]:
        case = scratch / name; case.mkdir()
        source = case / "fixture.c"
        source.write_text('#include <stdint.h>\n#include <stdio.h>\n#include <stdlib.h>\nuint32_t ot_context_abi_version(void) { return ' + str(version) + '; }\n__attribute__((destructor)) static void release(void) { const char* p=getenv("ABI_VERIFIER_UNLOAD_MARKER"); if(p) { FILE* f=fopen(p,"w"); if(f) { fputs("unloaded",f); fclose(f); } } }\n')
        library = case / "libopentui.so"
        run([os.environ.get("CC", "cc"), "-shared", "-fPIC", source, "-o", library])
        manifest = json.loads(json.dumps(original))
        if trust_fixture:
            manifest["artifacts"]["linux-x64"]["sha256"] = hashlib.sha256(library.read_bytes()).hexdigest()
        lock = case / "opentui.lock.json"; lock.write_text(json.dumps(manifest))
        app = case / "app"
        run(["dotnet", "build", "native/AbiVerifier", "-c", "Release", "--artifacts-path", case / "build", "--output", app, f"-p:AbiLockFile={lock}"])
        shutil.copyfile(library, app / "libopentui.so")
        env = dict(os.environ)
        marker = case / "unloaded"
        if trust_fixture:
            env["ABI_VERIFIER_UNLOAD_MARKER"] = str(marker)
        result = subprocess.run([str(app / "AbiVerifier"), "--load-only"], text=True, capture_output=True, env=env)
        if result.returncode == 0 or message not in result.stderr:
            raise RuntimeError(f"Loader fixture {name} did not fail correctly:\n{result.stdout}\n{result.stderr}")
        if trust_fixture and "Failed initialization released module before reporting error" not in result.stderr:
            raise RuntimeError("Loader did not free rejected module before failure boundary")
        print("Loader isolated negative passed: " + name)


def main():
    # NativeAOT runtime/compiler packs can be large. Never create a fresh cache
    # under a developer's nearly-full home directory for this isolated consumer.
    os.environ.setdefault("NUGET_PACKAGES", "/tmp/opencode/opentui-abi-nuget")
    os.environ.setdefault("NUGET_HTTP_CACHE_PATH", "/tmp/opencode/opentui-abi-nuget-http")
    scratch = Path(tempfile.mkdtemp(prefix="opentui-abi-verification-", dir="/tmp/opencode"))
    success = False
    try:
        run(["python3", "native/AbiGenerator/generate.py", "--check"])
        run(["python3", "native/AbiGenerator/tests.py"])
        run(["dotnet", "build", "native/AbiVerifier", "-c", "Release", "--artifacts-path", scratch / "jit-build", "--output", scratch / "jit"])
        run([scratch / "jit/AbiVerifier"])
        loader_tests(scratch)
        for name, options in [("trimmed-jit", ["-p:PublishTrimmed=true", "-p:PublishAot=false"]), ("nativeaot", ["-p:PublishAot=true"])]:
            output = scratch / name
            run(["dotnet", "publish", "native/AbiVerifier", "-c", "Release", "-r", "linux-x64", "--self-contained", "true", "--artifacts-path", scratch / (name + "-build"), "--output", output, *options])
            run([output / "AbiVerifier"])
        success = True
        print("ABI gate passed (NOT full runtime/package compatibility).")
    finally:
        if success:
            shutil.rmtree(scratch)  # Only this run's unique owned tree.
        else:
            print("Failure diagnostics retained: " + str(scratch))


if __name__ == "__main__":
    main()
