#!/usr/bin/env python3
"""One-time review aid: snapshot standalone source declarations and ownership.
Not called during build or generation; review the explicit emitted JSON diff.
"""
import hashlib
import json
from pathlib import Path
import re
import sys
import tarfile
sys.dont_write_bytecode = True
from clang import Clang
from generate import normalize

root = Path(sys.argv[1])
here = Path(__file__).resolve().parent.parent
zig = (root / "packages/native/src/yoga.zig").read_text()
header = here / "yoga-abi.h"
model = normalize(Clang(), header, standalone=True)
declarations = {}
for name in model["functions"]:
    if name.startswith("yoga"):
        match = re.search(r"(?:pub )?export fn " + name + r"\([^\n]+\) [^{]+", zig)
        if not match:
            raise ValueError("Missing reviewed export: " + name)
        declarations[name] = match[0].strip()
    else:
        declarations[name] = "void otYogaConfigSetRoundsPositionsFromAbsoluteEdges(YGConfigRef config, uint32_t enabled) OT_YOGA_NOEXCEPT;"

pointers = {}
for name, fn in {**model["functions"], **model["callbacks"]}.items():
    for i, t in list(enumerate(fn["args"])) + [("returns", fn["result"])]:
        if t["kind"] not in ("pointer", "callback"):
            continue
        is_callback = t["kind"] == "callback"
        nullable = "always" if is_callback or i == "returns" else "never"
        pointers[f"{name}:{i}"] = {
            "nullable": nullable, "lifetime": "measure" if is_callback else "call",
            "ownership": "config-local retained callbacks; clear using the identical measure pointer before freeing state; synchronous owner-thread; never unwind" if is_callback else "private borrowed Yoga config/node; node retains config; query results borrowed; output undefined on failure; success create transfers ownership, free only via Zig checked wrapper",
        }
for key in ("yogaConfigSetCallbacks:1", "yogaConfigSetCallbacks:2", "yogaConfigClearCallbacks:1"):
    pointers[key]["nullable"] = "never"
pointers["yogaNodeCreateWithConfigChecked:1"]["result"] = "Owned node on success, keep config alive; free with yogaNodeFreeChecked. On failure no transfer."
pointers["yogaConfigCreateChecked:0"]["result"] = "Owned Zig-bookkept config on success, free with yogaConfigFreeChecked; BUSY leaves live config intact. On failure no transfer."
pointers["yogaNodeStyleSetPositionsChecked:2"]["minimumElements"] = 4
pointers["yogaNodeStyleSetPositionsChecked:3"]["minimumElements"] = 4

sources = {}
paths = ["packages/native/src/yoga.zig", "packages/native/src/yoga-bridge.h", "packages/native/src/yoga-bridge.cpp", "packages/native/src/yoga-vocabulary.h", "packages/native/include/opentui.h", "packages/core/src/yoga.ts"]
for path in paths:
    sources[path] = hashlib.sha256((root / path).read_bytes()).hexdigest()
with tarfile.open(root / "packages/native/src/vendor/zig-deps.tar.gz") as archive:
    for entry in archive.getmembers():
        if re.fullmatch(r"yoga/yoga/[^/]+\.h", entry.name):
            sources["dependencies/" + entry.name] = hashlib.sha256(archive.extractfile(entry).read()).hexdigest()
print(json.dumps({
    "sourceCommit": "d4a2af24ba50636da5f222367f91746a1bf89644",
    "notes": "Separate manually reviewed C metadata for exact Zig exports. Status is uint32 0..6, not ot_status. All functions C calling convention; Zig bool uses a single u8. Config/Node are opaque YG pointers with Zig bookkeeping: never mix raw otYogaConfigCreate. No default config, test hooks, valist logger or transitive YG imports. Changes require re-review of declarations, upstream yoga.ts, bridge and Yoga headers, not symbol-name survival.",
    "sources": dict(sorted(sources.items())), "declarations": declarations,
    "callbackDeclarations": {
        "JsMeasureCallback": "const JsMeasureCallback = *const fn (?*anyopaque, f32, u32, f32, u32) callconv(.c) void;",
        "JsDirtiedCallback": "const JsDirtiedCallback = *const fn (?*anyopaque) callconv(.c) void;",
    },
    "compilerConstants": {
        "OT_YOGA_DISPLAY_FLEX": "YGDisplayFlex", "OT_YOGA_DISPLAY_NONE": "YGDisplayNone", "OT_YOGA_DISPLAY_CONTENTS": "YGDisplayContents",
        "OT_YOGA_ERRATA_NONE": "YGErrataNone", "OT_YOGA_ERRATA_STRETCH_FLEX_BASIS": "YGErrataStretchFlexBasis",
        "OT_YOGA_ERRATA_ABSOLUTE_POSITION_WITHOUT_INSETS_EXCLUDES_PADDING": "YGErrataAbsolutePositionWithoutInsetsExcludesPadding",
        "OT_YOGA_ERRATA_ABSOLUTE_PERCENT_AGAINST_INNER_SIZE": "YGErrataAbsolutePercentAgainstInnerSize",
        "OT_YOGA_ERRATA_ALL": "YGErrataAll", "OT_YOGA_ERRATA_CLASSIC": "YGErrataClassic",
        "OT_YOGA_EXPERIMENTAL_WEB_FLEX_BASIS": "YGExperimentalFeatureWebFlexBasis",
    },
    "reviewedSignatures": {name: hashlib.sha256(json.dumps(fn, sort_keys=True, separators=(",", ":")).encode()).hexdigest() for name, fn in {**model["functions"], **model["callbacks"]}.items()},
    "pointers": pointers, "addresses": {}, "enums": {
        "NativeYogaStatus": {"flags": False, "members": ["OT_YOGA_" + n for n in ("OK", "INVALID_ARGUMENT", "OUT_OF_MEMORY", "EXCEPTION", "POISONED", "BUSY", "DEPTH_LIMIT")]},
        "NativeYogaDisplay": {"flags": False, "members": ["OT_YOGA_DISPLAY_FLEX", "OT_YOGA_DISPLAY_NONE", "OT_YOGA_DISPLAY_CONTENTS"]},
        "NativeYogaErrata": {"flags": True, "members": ["OT_YOGA_ERRATA_NONE", "OT_YOGA_ERRATA_STRETCH_FLEX_BASIS", "OT_YOGA_ERRATA_ABSOLUTE_POSITION_WITHOUT_INSETS_EXCLUDES_PADDING", "OT_YOGA_ERRATA_ABSOLUTE_PERCENT_AGAINST_INNER_SIZE", "OT_YOGA_ERRATA_ALL", "OT_YOGA_ERRATA_CLASSIC"]},
    },
}, indent=2))
