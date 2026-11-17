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
from generate import ROOT, generate, normalize, probe, validate_policy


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
            ("typedef struct ot_s { unsigned x:1; } ot_s;", "bitfield"),
            ("int __attribute__((ms_abi)) ot_bad(int);", "convention"),
            ("int ot_bad(int, ...);", "variadic"),
            ("typedef enum ot_e { A, B } ot_e;", "declaration"),
        ]:
            synthetic.write_text(source)
            reject(lambda: normalize(clang, synthetic), expected)
        synthetic.write_text("#include <stdint.h>\n#define OT_NEG (-INT32_C(7))\n#define OT_HIGH UINT32_C(0xFFFFFFFF)\n#define OT_ALIAS OT_HIGH\n#define OT_EXPR (UINT32_C(4096) * UINT32_C(88))\n#define OT_COUNT UINT32_C(3)\ntypedef struct ot_s { uint16_t x[OT_COUNT]; } ot_s;\n")
        simple = normalize(clang, synthetic)
        constants = probe(simple, synthetic, scratch)
        check(constants["OT_NEG"] == {"type": "int", "value": -7}, "signed macro")
        check(constants["OT_ALIAS"] == constants["OT_HIGH"] == {"type": "uint", "value": 4294967295}, "alias/high bits")
        check(constants["OT_EXPR"]["value"] == 360448 and simple["records"]["ot_s"]["fields"][0]["type"]["count"] == 3, "compiler expressions and macro array bounds")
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
    print("Generator negative/determinism tests passed: unsupported constructs/conventions, new fields/arrays/callbacks, policy coverage, compiler constants, all 94/55 inventories, non-writing stale check")


if __name__ == "__main__":
    main()
