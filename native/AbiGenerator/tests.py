#!/usr/bin/env python3
"""Focused compiler/generator regressions. No fake layout or runtime resources."""
import copy
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
sys.dont_write_bytecode = True
from clang import Clang
from generate import ROOT, digest, generate, normalize, probe, validate_policy


def check(valid, message):
    if not valid:
        raise AssertionError(message)


def reject(action, expected):
    try:
        action()
    except ValueError as e:
        check(expected.lower() in str(e).lower(), str(e))
        return
    raise AssertionError("Expected failure: " + expected)


def locked_build_tests(scratch, header):
    # Copy the real generator and production target into an isolated checkout
    # shape. No production header/output/lock is modified by these regressions.
    fixture = scratch / "locked-build"
    native = fixture / "native"
    generator = native / "AbiGenerator"
    generator.mkdir(parents=True)
    for source in (ROOT / "native/AbiGenerator").glob("*.py"):
        shutil.copyfile(source, generator / source.name)
    for name in ("abi-policy.json", "yoga-policy.json", "yoga-abi.h", "NativeAbi.targets"):
        shutil.copyfile(ROOT / "native" / name, native / name)
    shutil.copyfile(ROOT / "global.json", fixture / "global.json")
    stage = fixture / ".build_output/native/0.8.4/linux-x64"
    stage.mkdir(parents=True)
    candidate_header = stage / "opentui.h"
    candidate_header.write_bytes(header.read_bytes())
    cache = fixture / ".build_output/cache"
    cache.mkdir()
    archive = "58226a31d3ef1efaf2ad1319bc6843a64a6d7d7ce1c91c734aa448084dbc8917.source"
    (cache / archive).symlink_to(ROOT / ".build_output/cache" / archive)
    project = fixture / "Check.proj"
    project.write_text('<Project><Import Project="native/NativeAbi.targets" /></Project>\n')
    output = fixture / "Bbt.OpenTui/Interop/Generated"
    lock_path = native / "opentui.lock.json"
    original_lock = (ROOT / "native/opentui.lock.json").read_bytes()
    original_policy = (native / "abi-policy.json").read_bytes()

    def candidate():
        result = subprocess.run([sys.executable, str(generator / "generate.py")], cwd=fixture, text=True, capture_output=True)
        check(result.returncode == 0, "candidate generation must not require a published lock:\n" + result.stdout + result.stderr)

    def snapshot():
        return {str(p.relative_to(fixture)): (digest(p.read_bytes()), p.stat().st_mtime_ns) for p in fixture.rglob("*") if p.is_file() and not p.is_symlink()}

    def target(expected=None):
        before = snapshot()
        result = subprocess.run(["dotnet", "msbuild", str(project), "-nologo", "-target:CheckGeneratedNativeAbi"], cwd=fixture, text=True, capture_output=True)
        text = result.stdout + result.stderr
        check((result.returncode == 0 and "ABI checked" in text) if expected is None else (result.returncode != 0 and expected in text), "production MSBuild check target:\n" + text)
        check(snapshot() == before, "build check must not rewrite inputs, outputs or the lock")

    # Fresh pin candidates work even before a lock exists. Once it is published,
    # the exact production MSBuild target must accept the unchanged candidate.
    candidate()
    check(not lock_path.exists(), "candidate generation does not publish a lock")
    lock_path.write_bytes(original_lock)
    target()

    candidate_header.write_text(header.read_text().replace("uint32_t generation;\n} ot_handle;", "uint32_t generation;\n    uint32_t added;\n} ot_handle;", 1))
    candidate()
    check(json.loads((output / "abi-model.json").read_text())["records"]["ot_handle"]["size"] == 24, "review reproduction changes handle size 16 -> 24")
    check(lock_path.read_bytes() == original_lock, "regeneration leaves the old library lock unchanged")
    target("Locked ABI header checksum mismatch")

    candidate_header.write_bytes(header.read_bytes())
    (native / "abi-policy.json").write_bytes(original_policy + b"\n")
    candidate()
    target("Locked generated ABI fingerprint mismatch")
    (native / "abi-policy.json").write_bytes(original_policy)
    candidate()
    for field, value, expected in [
        ("sourceCommit", "0" * 40, "Locked ABI source commit mismatch"),
        ("target", "aarch64-unknown-linux-gnu", "Locked ABI target mismatch"),
        ("fingerprint", "0" * 64, "Locked generated ABI fingerprint mismatch"),
    ]:
        lock = json.loads(original_lock)
        (lock if field == "sourceCommit" else lock["generatedAbi"])[field] = value
        lock_path.write_text(json.dumps(lock))
        target(expected)
    lock_path.write_bytes(original_lock)
    target()
    print("Locked identity/MSBuild regressions passed: fresh candidates, unrepinned 24-byte handle, policy fingerprint, source commit and target; all checks non-writing")


def main():
    clang = Clang()
    header = ROOT / ".build_output/native/0.8.4/linux-x64/opentui.h"
    policy_path = ROOT / "native/abi-policy.json"
    with tempfile.TemporaryDirectory(prefix="opentui-generator-tests-", dir="/tmp/opencode") as directory:
        scratch = Path(directory)
        synthetic = scratch / "synthetic.h"
        for source, expected in [
            ("typedef union ot_u { int x; float y; } ot_u;", "union"),
            ("#pragma pack(push, 1)\ntypedef struct ot_s { int x; double y; } ot_s;\n#pragma pack(pop)", "packing"),
            ("typedef struct __attribute__((packed)) ot_s { int x; double y; } ot_s;", "packing"),
            ("typedef struct ot_s { unsigned char x; unsigned value __attribute__((packed)); } ot_s;", "attribute"),
            ("typedef struct ot_s { unsigned value __attribute__((aligned(16))); } ot_s;", "attribute"),
            ("typedef struct ot_s { _Alignas(16) unsigned value; } ot_s;", "attribute"),
            ("typedef unsigned ot_aligned __attribute__((aligned(16))); typedef struct ot_s { ot_aligned value; } ot_s;", "attribute"),
            ('_Pragma("pack(push, 1)")\ntypedef struct ot_s { unsigned char x; unsigned value; } ot_s;\n_Pragma("pack(pop)")', "packing"),
            ('#define DO_PRAGMA(x) _Pragma(#x)\nDO_PRAGMA(pack(push, 1))\ntypedef struct ot_s { unsigned char x; unsigned value; } ot_s;\nDO_PRAGMA(pack(pop))', "packing"),
            ('_Pragma("pack(push, 1)")\ntypedef struct ot_s { unsigned char x; } ot_s;\n_Pragma("pack(pop)")', "packing"),
            ("typedef struct ot_s { unsigned x:1; } ot_s;", "bitfield"),
            ("int __attribute__((ms_abi)) ot_bad(int);", "convention"),
            ("int ot_bad(int, ...);", "variadic"),
            ("typedef enum ot_e { A, B } ot_e;", "declaration"),
            ("typedef void (*ot_cb)(void); typedef struct ot_s { ot_cb values[2]; } ot_s;", "Unsupported array"),
        ]:
            synthetic.write_text(source)
            reject(lambda: normalize(clang, synthetic), expected)
        synthetic.write_text("#include <stdint.h>\n#define OT_NEG (-INT32_C(7))\n#define OT_HIGH UINT32_C(0xFFFFFFFF)\n#define OT_ALIAS OT_HIGH\n#define OT_EXPR (UINT32_C(4096) * UINT32_C(88))\n#define OT_COUNT UINT32_C(3)\ntypedef struct ot_s { uint16_t x[OT_COUNT]; } ot_s;\n")
        simple = normalize(clang, synthetic)
        constants = probe(simple, synthetic, scratch)
        check(constants["OT_NEG"] == {"type": "int", "value": -7}, "signed macro")
        check(constants["OT_ALIAS"] == constants["OT_HIGH"] == {"type": "uint", "value": 4294967295}, "alias/high bits")
        check(constants["OT_EXPR"]["value"] == 360448 and simple["records"]["ot_s"]["fields"][0]["type"]["count"] == 3, "compiler expressions and macro array bounds")
        # An attribute on an included typedef is not a main-header attribute
        # cursor. The independent C natural-layout oracle must still reject it,
        # even though Clang and C agree on the attributed size/alignment/offsets.
        (scratch / "aligned.h").write_text("typedef unsigned ot_aligned __attribute__((aligned(16)));\n")
        synthetic.write_text('#include "aligned.h"\ntypedef struct ot_s { unsigned char x; ot_aligned value; } ot_s;\n')
        attributed = normalize(clang, synthetic)
        check(attributed["records"]["ot_s"]["align"] == 16, "compiler observes attributed native layout")
        reject(lambda: probe(attributed, synthetic, scratch), "Unsupported non-natural")
        callback_header = scratch / "external_callback.h"
        callback_header.write_text("typedef void (*external_cb)(void);\n")
        synthetic.write_text('#include "external_callback.h"\ntypedef external_cb ot_cb;\ntypedef struct ot_s { ot_cb value; } ot_s;\n')
        ordinary_callback = normalize(clang, synthetic)
        probe(ordinary_callback, synthetic, scratch)
        callback_header.write_text("typedef void (*external_cb)(void) __attribute__((aligned(16)));\ntypedef external_cb external_alias;\n")
        for declaration in [
            "typedef external_cb ot_cb; typedef struct ot_s { ot_cb value; } ot_s;",
            "typedef external_alias ot_cb; typedef ot_cb ot_alias; typedef struct ot_s { ot_alias value; } ot_s;",
            "typedef external_alias ot_cb; typedef struct ot_s { unsigned char tag; ot_cb first; ot_cb second; } ot_s;",
        ]:
            synthetic.write_text('#include "external_callback.h"\n' + declaration + "\n")
            callback_alias = normalize(clang, synthetic)
            check(callback_alias["records"]["ot_s"]["align"] == 16, "compiler observes included callback alias alignment")
            reject(lambda: probe(callback_alias, synthetic, scratch), "Unsupported non-natural")
        model = normalize(clang, header)
        policy = json.loads(policy_path.read_text())
        validate_policy(model, policy)
        missing = copy.deepcopy(policy); del missing["pointers"]["ot_context_create:0"]
        reject(lambda: validate_policy(model, missing), "Missing/unused")
        unused = copy.deepcopy(policy); unused["pointers"]["ot_invented:0"] = policy["pointers"]["ot_context_create:0"]
        reject(lambda: validate_policy(model, unused), "Missing/unused")
        stale = copy.deepcopy(policy); stale["reviewedSignatures"]["ot_context_create"] = "0" * 64
        reject(lambda: validate_policy(model, stale), "Stale signature policy")
        versioned = [r for r in model["records"].values() if [f["name"] for f in r["fields"]][:2] == ["struct_size", "abi_version"]]
        check(len(model["records"]) == 94 and len(model["functions"]) == 270 and len(model["callbacks"]) == 3 and len(model["macros"]) == 705 and len(versioned) == 55, "whole header inventory")
        sentinel = {"ot_handle": (16, 8), "ot_buffer_lease_snapshot": (80, 8), "ot_scene_scroll_options": (144, 4), "ot_scene_scroll_state": (360, 8), "ot_diagnostic": (4112, 4)}
        for name, (size, align) in sentinel.items():
            check((model["records"][name]["size"], model["records"][name]["align"]) == (size, align), name)
        first = generate(header, policy_path, scratch)
        copied = scratch / "different-location.h"; copied.write_bytes(header.read_bytes())
        second = generate(copied, policy_path, scratch)
        check(first == second, "deterministic, location-independent regeneration")
        for replacement, expected in [
            ("uint32_t slot __attribute__((aligned(16)));", "attribute"),
            ("uint32_t slot __attribute__((packed));", "attribute"),
        ]:
            copied.write_text(header.read_text().replace("uint32_t slot;", replacement, 1))
            reject(lambda: generate(copied, policy_path, scratch), expected)
        for text in first.values():
            check(text.endswith("\n") and not text.endswith("\n\n"), "exactly one generated EOF newline")
        for before, after in [
            ("uint64_t context_id;", "uint64_t context_id; uint32_t added;"),
            ("uint32_t border_chars[11];", "uint32_t border_chars[12];"),
        ]:
            check(before in header.read_text(), "mutation fixture is real")
            copied.write_text(header.read_text().replace(before, after))
            changed = generate(copied, policy_path, scratch)
            check(changed != first, "new field/array/callback shape changes generation")
        before = "float width, uint32_t width_mode, float height, uint32_t height_mode, float *out_size"
        after = "double width, uint32_t width_mode, float height, uint32_t height_mode, float *out_size"
        check(before in header.read_text(), "callback mutation fixture")
        copied.write_text(header.read_text().replace(before, after))
        reject(lambda: generate(copied, policy_path, scratch), "Stale signature policy")
        output = scratch / "output"; output.mkdir()
        for name, text in first.items():
            (output / name).write_text(text)
        (output / "NativeTypes.g.cs").write_text(first["NativeTypes.g.cs"] + "// stale\n")
        def snapshot():
            return {p.name: (p.read_bytes(), p.stat().st_mtime_ns) for p in output.iterdir()}
        old = snapshot()
        result = subprocess.run([sys.executable, str(ROOT / "native/AbiGenerator/generate.py"), "--check", "--output", str(output)], text=True, capture_output=True)
        check(result.returncode != 0 and "Stale generated ABI" in result.stderr, "stale output fails")
        check(snapshot() == old, "stale check does not rewrite files or timestamps")
        locked_build_tests(scratch, header)
    print("Generator negative/determinism tests passed: unsupported constructs/conventions, new fields/arrays/callbacks, policy coverage, compiler constants, all 94/55 inventories, non-writing stale check")


if __name__ == "__main__":
    main()
