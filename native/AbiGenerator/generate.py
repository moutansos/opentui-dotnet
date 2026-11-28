#!/usr/bin/env python3
"""Fail-closed compiler-backed pinned ABI generator; requires Python 3.11+."""
import argparse
import contextlib
import hashlib
import json
import os
from pathlib import Path
import re
import platform
import subprocess
import tempfile
import sys
from itertools import chain
import io
import tarfile

sys.dont_write_bytecode = True
from clang import Clang

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
TARGET = "x86_64-unknown-linux-gnu"
PRIMITIVES = {"Void": "void", "UChar": "byte", "SChar": "sbyte", "UShort": "ushort", "Short": "short",
              "UInt": "uint", "Int": "int", "ULong": "ulong", "Long": "long", "ULongLong": "ulong", "LongLong": "long",
              "Float": "float", "Double": "double"}
CS_C = {"void": "void", "byte": "uint8_t", "sbyte": "int8_t", "ushort": "uint16_t", "short": "int16_t",
        "uint": "uint32_t", "int": "int32_t", "ulong": "uint64_t", "long": "int64_t", "float": "float", "double": "double"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def run(args):
    p = subprocess.run(args, text=True, capture_output=True)
    require(p.returncode == 0, f"{args[0]} failed:\n{p.stderr}")
    return p.stdout


def normalize(clang, header, standalone=False):
    # Ask the preprocessor to expand _Pragma and pragma-producing macros too.
    # Inspecting the literal header alone misses those packing directives.
    preprocessed = run([os.environ.get("CC", "cc"), "-x", "c", "-std=c11", "-Werror", "-E", "-P", str(header.resolve())])
    require(not re.search(r"^\s*#\s*pragma\s+(?:pack\b|options\s+align\b|align\b|ms_struct\b)", preprocessed, re.M), "Unsupported packing directive (compiler-expanded)")

    def reject_attributes(cursor):
        require(not clang.isAttribute(cursor.kind), "Unsupported declaration attribute/packing/calling convention: " + clang.kind(cursor))
        for child in clang.children(cursor):
            reject_attributes(child)

    def type_of(t):
        canonical = clang.getCanonicalType(t)
        kind = clang.text(clang.getTypeKindSpelling(canonical.kind))
        spelling = clang.text(clang.getTypeSpelling(t))
        if kind in PRIMITIVES:
            cs = PRIMITIVES[kind]
            if cs != "void":
                require(clang.Type_getSizeOf(t) == {"byte": 1, "sbyte": 1, "ushort": 2, "short": 2, "uint": 4, "int": 4, "ulong": 8, "long": 8, "float": 4, "double": 8}[cs], "Unexpected primitive width: " + spelling)
            return {"kind": "scalar", "cs": cs, "c": CS_C[cs]}
        if kind == "Record":
            declaration = clang.getTypeDeclaration(canonical)
            require(clang.kind(declaration) == "StructDecl", "Unsupported union: " + spelling)
            name = clang.name(declaration)
            if standalone:
                name = {"YGConfig": "ot_yoga_config", "YGNode": "ot_yoga_node"}.get(name, name)
            require(name.startswith("ot_"), "Unsupported record: " + spelling)
            return {"kind": "record", "cs": name, "c": name}
        if kind == "Pointer":
            element = type_of(clang.getPointeeType(canonical))
            if element["kind"] == "function":
                return {**element, "kind": "callback", "c": spelling}
            return {"kind": "pointer", "element": element, "const": bool(clang.isConstQualifiedType(clang.getPointeeType(canonical))), "cs": element["cs"] + "*", "c": spelling}
        if kind == "ConstantArray":
            element = type_of(clang.getArrayElementType(canonical))
            count = clang.getArraySize(canonical)
            require(element["kind"] in ("scalar", "record") and count > 0, "Unsupported array: " + spelling)
            return {"kind": "array", "element": element, "count": count, "cs": element["cs"], "c": spelling}
        if kind == "FunctionProto":
            require(clang.getFunctionTypeCallingConv(canonical) == 1 and not clang.isFunctionTypeVariadic(canonical), "Unsupported calling convention/variadic prototype: " + spelling)
            result = type_of(clang.getResultType(canonical))
            args = [type_of(clang.getArgType(canonical, i)) for i in range(clang.getNumArgTypes(canonical))]
            return {"kind": "function", "result": result, "args": args, "cs": "delegate* unmanaged[Cdecl]<" + ", ".join(t["cs"] for t in args + [result]) + ">", "c": spelling}
        raise ValueError("Unsupported compiler type " + kind + ": " + spelling)

    records, functions, callbacks, macros = {}, {}, {}, []
    with contextlib.contextmanager(clang.parse)(header) as unit:
        for cursor in clang.children(unit):
            if not clang.Location_isFromMainFile(clang.getCursorLocation(cursor)):
                continue
            kind, name = clang.kind(cursor), clang.name(cursor)
            if kind in ("inclusion directive", "macro expansion"):
                continue
            if kind == "macro definition":
                if name.startswith("OT_"):
                    require(not clang.Cursor_isMacroFunctionLike(cursor), "Unsupported function macro: " + name)
                    macros.append(name)
                continue
            # Attributes can be children of fields, typedefs or parameters, not
            # just records. Canonicalizing a type must not silently discard them.
            reject_attributes(cursor)
            if kind == "StructDecl":
                if not clang.isCursorDefinition(cursor):
                    continue
                require(name.startswith("ot_"), "Unsupported anonymous record")
                t = clang.getCursorType(cursor)
                fields = []
                for field in clang.children(cursor):
                    require(clang.kind(field) == "FieldDecl", "Unsupported record attribute/packing: " + name)
                    require(not clang.Cursor_isBitField(field), "Unsupported bitfield: " + name)
                    offset = clang.Cursor_getOffsetOfField(field)
                    require(offset >= 0 and offset % 8 == 0, "Unsupported offset: " + name)
                    fields.append({"name": clang.name(field), "type": type_of(clang.getCursorType(field)), "offset": offset // 8})
                records[name] = {"size": clang.Type_getSizeOf(t), "align": clang.Type_getAlignOf(t), "fields": fields}
            elif kind == "FunctionDecl":
                require(name.startswith(("yoga", "otYoga") if standalone else ("ot_",)), "Unsupported function: " + name)
                functions[name] = type_of(clang.getCursorType(cursor))
            elif kind == "TypedefDecl":
                t = type_of(clang.getTypedefDeclUnderlyingType(cursor))
                if t["kind"] == "callback":
                    callbacks[name] = t
            else:
                raise ValueError("Unsupported declaration " + kind + ": " + name)
    def check_type(t):
        if t["kind"] == "record":
            require(t["cs"] in records or t["cs"] in (("ot_yoga_config", "ot_yoga_node") if standalone else ("ot_context",)), "Unreviewed incomplete/included record: " + t["cs"])
        elif t["kind"] in ("pointer", "array"):
            check_type(t["element"])
        elif t["kind"] in ("function", "callback"):
            for a in t["args"] + [t["result"]]:
                check_type(a)
    for r in records.values():
        for field in r["fields"]:
            check_type(field["type"])
    for fn in chain(functions.values(), callbacks.values()):
        check_type(fn)
    return {"records": dict(sorted(records.items())), "functions": dict(sorted(functions.items())), "callbacks": dict(sorted(callbacks.items())), "macros": sorted(macros)}


def validate_policy(model, policy):
    pointers = {}
    for name, fn in chain(model["functions"].items(), model["callbacks"].items()):
        for i, t in list(enumerate(fn["args"])) + [("returns", fn["result"])]:
            if t["kind"] in ("pointer", "callback"):
                pointers[f"{name}:{i}"] = t
    require(set(pointers) == set(policy["pointers"]), "Missing/unused pointer policy entries: " + str(sorted(set(pointers) ^ set(policy["pointers"]))))
    for key, p in policy["pointers"].items():
        require(p["nullable"] in ("never", "always", "zero-count", "on-failure") and p["lifetime"] in ("call", "measure", "observer", "drain"), "Invalid pointer policy: " + key)
        require(bool(p["ownership"]), "Missing ownership: " + key)
        if p["nullable"] == "zero-count":
            require(bool(p.get("condition")), "Missing count condition: " + key)
            if "countParameter" in p:
                name = key.split(":")[0]
                fn = model["functions"].get(name) or model["callbacks"][name]
                index = p["countParameter"]
                require(isinstance(index, int) and 0 <= index < len(fn["args"]) and fn["args"][index]["kind"] == "scalar" and fn["args"][index]["cs"] in ("uint", "ulong"), "Invalid zero-count policy: " + key)
    signatures = {**model["functions"], **model["callbacks"]}
    require(set(signatures) == set(policy["reviewedSignatures"]), "Missing/unused signature policy")
    for name, fn in signatures.items():
        require(digest(json.dumps(fn, sort_keys=True, separators=(",", ":")).encode()) == policy["reviewedSignatures"][name], "Stale signature policy requires explicit pointer/callback review: " + name)
    fields = {f"{name}.{f['name']}" for name, r in model["records"].items() for f in r["fields"] if f["name"].endswith("_ptr") or (name == "ot_image_pixels" and f["name"] == "pixels")}
    require(fields == set(policy["addresses"]), "Missing/unused uint64 address policy")
    for key in fields:
        name, field = key.split(".")
        require(next(f for f in model["records"][name]["fields"] if f["name"] == field)["type"]["cs"] == "ulong", "Address must remain uint64: " + key)


def c_type(t):
    if t["kind"] in ("scalar", "record"):
        return t["c"]
    if t["kind"] == "pointer":
        return ("const " if t["const"] else "") + c_type(t["element"]) + "*"
    if t["kind"] == "array":
        return c_type(t["element"]) + f"[{t['count']}]"
    raise ValueError("Need named callback typedef")


def natural_layout_assertions(model):
    # Let the C compiler lay out unannotated copies of the normalized field
    # shapes, including nested records/arrays. This is an independent natural-
    # layout oracle, not a padding calculator or a comparison with the same
    # attributed source type. It also catches layout attributes hidden by an AST.
    text = ["#pragma pack(push, 0)"]
    callbacks = {}
    def natural_type(t):
        if t["kind"] == "callback":
            # An original callback typedef (including an included alias) can
            # carry alignment attributes. Rebuild its unannotated pointer type
            # from the canonical signature rather than retaining that typedef.
            key = t["cs"]
            if key not in callbacks:
                name = "abi_natural_callback_" + str(len(callbacks))
                callbacks[key] = name
                result = natural_type(t["result"])
                args = ", ".join(natural_type(a) for a in t["args"]) or "void"
                text.append(f"typedef {result} (*{name})({args});")
            return callbacks[key]
        if t["kind"] == "pointer":
            return ("const " if t["const"] else "") + natural_type(t["element"]) + "*"
        return c_type(t)

    complete, active = set(), set()
    def record(name):
        if name in complete:
            return
        require(name not in active, "Unsupported recursive value record: " + name)
        active.add(name)
        fields = []
        for field in model["records"][name]["fields"]:
            t = field["type"]
            element = t["element"] if t["kind"] == "array" else t
            if element["kind"] == "record":
                record(element["cs"])
                spelling = "abi_natural_" + element["cs"]
            else:
                spelling = natural_type(element)
            suffix = f"[{t['count']}]" if t["kind"] == "array" else ""
            fields.append(f"    {spelling} {field['name']}{suffix};")
        text.append(f"typedef struct abi_natural_{name} {{\n" + "\n".join(fields) + f"\n}} abi_natural_{name};")
        active.remove(name)
        complete.add(name)
    for name in model["records"]:
        record(name)
    text.append("#pragma pack(pop)")
    for name, r in model["records"].items():
        text.append(f'_Static_assert(sizeof({name}) == sizeof(abi_natural_{name}) && _Alignof({name}) == _Alignof(abi_natural_{name}), "Unsupported non-natural record layout: {name}");')
        for field in r["fields"]:
            text.append(f'_Static_assert(offsetof({name}, {field["name"]}) == offsetof(abi_natural_{name}, {field["name"]}), "Unsupported non-natural field layout: {name}.{field["name"]}");')
    return text


def probe(model, header, scratch):
    # Independently compile regenerated prototype types and compare them with the
    # header, then execute compiler-evaluated constants and layout observations.
    text = [f'#include "{header}"', '#include <stddef.h>', '#include <stdio.h>', '#include <inttypes.h>']
    text.append('_Static_assert(sizeof(void*) == 8, "Require 64-bit compiler target");')
    callback_names = {t["cs"]: n for n, t in model["callbacks"].items()}
    def c(t):
        return callback_names[t["cs"]] if t["kind"] == "callback" else c_type(t)
    text.extend(natural_layout_assertions(model))
    for name, fn in model["functions"].items():
        prototype = f"{c(fn['result'])} (*)({', '.join(c(t) for t in fn['args']) or 'void'})"
        text.append(f'_Static_assert(__builtin_types_compatible_p(__typeof__(&{name}), {prototype}), "{name}");')
    for name, fn in model["callbacks"].items():
        prototype = f"{c(fn['result'])} (*)({', '.join(c(t) for t in fn['args']) or 'void'})"
        text.append(f'_Static_assert(__builtin_types_compatible_p({name}, {prototype}), "{name}");')
    for name, r in model["records"].items():
        for field in r["fields"]:
            text.append(f'_Static_assert(__builtin_types_compatible_p(__typeof__((({name}*)0)->{field["name"]}), {c(field["type"])}), "{name}.{field["name"]} type");')
    text.append('int main(void) {')
    for name in model["macros"]:
        # _Generic records the expression's compiler type, including aliases,
        # signed INT32_C negatives and high bits. No Python expression evaluator.
        text.append(f'printf("M {name} %s %" PRId64 " %" PRIu64 "\\n", _Generic(({name}), int: "int", unsigned int: "uint", long: "long", unsigned long: "ulong", long long: "long", unsigned long long: "ulong"), (int64_t)({name}), (uint64_t)({name}));')
    for name, r in model["records"].items():
        text.append(f'printf("R {name} %zu %zu\\n", sizeof({name}), _Alignof({name}));')
        for field in r["fields"]:
            f = field["name"]
            text.append(f'printf("F {name} {f} %zu\\n", offsetof({name}, {f}));')
    text.append('return 0; }')
    source, exe = scratch / "probe.c", scratch / "probe"
    source.write_text("\n".join(text) + "\n")
    run([os.environ.get("CC", "cc"), "-std=c11", "-Wall", "-Wextra", "-Werror", str(source), "-o", str(exe)])
    constants = {}
    for line in run([str(exe)]).splitlines():
        parts = line.split()
        if parts[0] == "M":
            _, name, cs, signed, unsigned = parts
            constants[name] = {"type": cs, "value": int(unsigned if cs in ("uint", "ulong") else signed)}
        elif parts[0] == "R":
            _, name, size, align = parts
            require((int(size), int(align)) == (model["records"][name]["size"], model["records"][name]["align"]), "Compiler layout disagreement: " + name)
        elif parts[0] == "F":
            _, name, field, offset = parts
            require(int(offset) == next(f for f in model["records"][name]["fields"] if f["name"] == field)["offset"], "Compiler offset disagreement: " + name + "." + field)
    return constants


def emit(model, policy, fingerprint):
    banner = f"// <auto-generated/> ABI inputs SHA-256: {fingerprint}\n#nullable enable\nusing System.Runtime.CompilerServices;\nusing System.Runtime.InteropServices;\n\nnamespace Bbt.OpenTui.Interop;\n\n"
    api = [banner, 'internal static unsafe partial class Native\n{\n    internal const string Library = "bbt-opentui-pinned";\n\n    static Native() => NativeRuntime.EnsureLoaded();\n']
    for name, fn in model["functions"].items():
        api += [f'\n    [LibraryImport(Library, EntryPoint = "{name}")]\n', '    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]\n',
                f"    internal static partial {fn['result']['cs']} {name}({', '.join(t['cs'] + ' p' + str(i) for i, t in enumerate(fn['args']))});\n"]
    api.append("}\n")
    types, arrays = [banner, "// Opaque identities. Never allocate, dereference or infer their size.\ninternal struct ot_context;\ninternal struct ot_yoga_config;\ninternal struct ot_yoga_node;\n\n"], {}
    checks = [banner, "internal static unsafe class GeneratedLayoutChecks\n{\n    internal static void Verify()\n    {\n"]
    for name, r in model["records"].items():
        types.append(f"[StructLayout(LayoutKind.Sequential)]\ninternal unsafe struct {name}\n{{\n")
        for f in r["fields"]:
            t = f["type"]
            if t["kind"] == "array" and t["element"]["kind"] == "scalar":
                types.append(f"    internal fixed {t['cs']} @{f['name']}[{t['count']}];\n")
            elif t["kind"] == "array":
                helper = f"{t['cs']}_array_{t['count']}"
                arrays[helper] = t
                types.append(f"    internal {helper} @{f['name']};\n")
                checks.append(f"        {helper} stride_{name}_{f['name']} = default;\n        Check(sizeof({helper}) == sizeof({t['cs']}) * {t['count']} && Unsafe.ByteOffset(ref stride_{name}_{f['name']}[0], ref stride_{name}_{f['name']}[1]) == sizeof({t['cs']}), \"{helper} stride\");\n")
            else:
                types.append(f"    internal {t['cs']} @{f['name']};\n")
        names = [f["name"] for f in r["fields"]]
        direct = names[:2] == ["struct_size", "abi_version"]
        draw = bool(r["fields"] and r["fields"][0]["type"]["cs"] == "ot_buffer_draw_header")
        if direct:
            types.append(f"\n    internal static {name} Init() => new() {{ struct_size = (uint)sizeof({name}), abi_version = NativeConstants.OT_CONTEXT_ABI_VERSION }};\n")
        elif draw:
            field = r["fields"][0]["name"]
            types.append(f"\n    internal static {name} Init() => new() {{ {field} = new() {{ struct_size = (uint)sizeof({name}), abi_version = NativeConstants.OT_CONTEXT_ABI_VERSION }} }};\n")
        types.append("}\n\n")
        checks.append(f"        Check(sizeof({name}) == {r['size']} && !RuntimeHelpers.IsReferenceOrContainsReferences<{name}>(), \"{name} size/references\");\n")
        checks.append(f"        Check((int)Marshal.OffsetOf<Align_{name}>(nameof(Align_{name}.value)) == {r['align']}, \"{name} alignment\");\n")
        for f in r["fields"]:
            checks.append(f"        Check((int)Marshal.OffsetOf<{name}>(\"{f['name']}\") == {f['offset']}, \"{name}.{f['name']} offset\");\n")
        if direct or draw:
            prefix = "" if direct else r["fields"][0]["name"] + "."
            # Byte comparison verifies reserved fields, arrays, nested records and
            # padding are all zero, except the two documented version words.
            checks.append(f"        {name} init_{name} = {name}.Init();\n        Check(init_{name}.{prefix}struct_size == sizeof({name}) && init_{name}.{prefix}abi_version == NativeConstants.OT_CONTEXT_ABI_VERSION, \"{name} initializer\");\n        init_{name}.{prefix}struct_size = init_{name}.{prefix}abi_version = 0;\n        foreach (byte b in new ReadOnlySpan<byte>(&init_{name}, sizeof({name}))) Check(b == 0, \"{name} reserved/default zero\");\n")
    for helper, t in sorted(arrays.items()):
        types.append(f"[InlineArray({t['count']})]\ninternal struct {helper}\n{{\n    private {t['cs']} element;\n}}\n\n")
    checks.append("    }\n\n    private static void Check(bool valid, string name)\n    {\n        if (!valid) throw new InvalidDataException(\"Managed/native ABI mismatch: \" + name);\n    }\n")
    for name in model["records"]:
        checks.append(f"\n    [StructLayout(LayoutKind.Sequential)]\n    private struct Align_{name}\n    {{\n        internal byte prefix;\n        internal {name} value;\n    }}\n")
    checks.append("}\n")
    constants = [banner, "internal static class NativeConstants\n{\n"]
    for name, value in model["constants"].items():
        suffix = {"int": "", "uint": "U", "long": "L", "ulong": "UL"}[value["type"]]
        constants.append(f"    internal const {value['type']} {name} = {value['value']}{suffix};\n")
    constants.append("}\n")
    for enum, group in policy["enums"].items():
        require(group["members"] and all(n in model["constants"] for n in group["members"]), "Unused enum policy: " + enum)
        cs = model["constants"][group["members"][0]]["type"]
        require(all(model["constants"][n]["type"] == cs for n in group["members"]), "Mixed enum widths: " + enum)
        constants.append(("\n[Flags]" if group["flags"] else "") + f"\ninternal enum {enum} : {cs}\n{{\n")
        for member in group["members"]:
            constants.append(f"    {member} = NativeConstants.{member},\n")
        constants.append("}\n")
    return {"NativeApi.g.cs": "".join(api), "NativeTypes.g.cs": "".join(types).rstrip("\n") + "\n", "NativeConstants.g.cs": "".join(constants), "NativeLayoutChecks.g.cs": "".join(checks)}


def source_audit(archive_path, policy, yoga_policy, scratch):
    data = archive_path.read_bytes()
    require(digest(data) == "58226a31d3ef1efaf2ad1319bc6843a64a6d7d7ce1c91c734aa448084dbc8917", "Pinned upstream source archive checksum mismatch")
    prefix = "opentui-" + policy["sourceCommit"] + "/"
    with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as source:
        def member(path):
            entry = source.getmember(prefix + path)
            require(entry.isfile(), "Non-regular source input")
            return source.extractfile(entry).read()
        pointer_source = policy["reviewedPointerSource"]
        require(digest(member(pointer_source["path"])) == pointer_source["sha256"], "Pointer metadata changed; explicit review required")
        dependency = member("packages/native/src/vendor/zig-deps.tar.gz")
        require(digest(dependency) == "3c8e264a56157afdaca85c70e27af3838e6be77f38f9b926e10b3e5be03e6385", "Pinned Yoga dependency source checksum mismatch")
        inputs = {}
        with tarfile.open(fileobj=io.BytesIO(dependency), mode="r:gz") as deps:
            for path, expected in yoga_policy["sources"].items():
                if path.startswith("dependencies/"):
                    entry = deps.getmember(path.removeprefix("dependencies/"))
                    require(entry.isfile(), "Non-regular Yoga input")
                    content = deps.extractfile(entry).read()
                else:
                    content = member(path)
                require(digest(content) == expected, "Standalone Yoga source changed: " + path)
                inputs[path] = content
        zig = inputs["packages/native/src/yoga.zig"].decode()
        for name, declaration in yoga_policy["declarations"].items():
            text = inputs["packages/native/src/yoga-bridge.h"].decode() if name.startswith("otYoga") else zig
            require(declaration in text, "Standalone Yoga declaration changed: " + name)
        for declaration in yoga_policy["callbackDeclarations"].values():
            require(declaration in zig, "Standalone Yoga callback changed")
        # Compile against the ACTUAL bridge and public Yoga headers, not only
        # against our reviewed wrapper metadata. No headers are fetched here.
        for path, content in inputs.items():
            if path.endswith(".h"):
                dest = scratch / (path.removeprefix("dependencies/yoga/") if path.startswith("dependencies/") else path)
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(content)
        return inputs


def yoga_signature_audit(model, policy):
    # A narrow, fail-closed audit of the separately reviewed Zig export metadata,
    # NOT a C parser. Clang remains the C type/layout frontend. These exact source
    # declarations were reviewed against yoga.ts and the exception-catching bridge.
    require(model["callbacks"]["ot_yoga_measure_callback"]["cs"] == "delegate* unmanaged[Cdecl]<void*, float, uint, float, uint, void>" and model["callbacks"]["ot_yoga_dirtied_callback"]["cs"] == "delegate* unmanaged[Cdecl]<void*, void>", "Yoga callback metadata disagrees with reviewed source")
    types = {"Status": "uint", "u32": "uint", "u64": "ulong", "f32": "float", "bool": "byte", "void": "void",
             "YGConfigRef": "ot_yoga_config*", "YGConfigConstRef": "ot_yoga_config*", "YGNodeRef": "ot_yoga_node*", "YGNodeConstRef": "ot_yoga_node*",
             "?*YGConfigRef": "ot_yoga_config**", "?*YGNodeRef": "ot_yoga_node**", "?*ExternalYogaLayout": "ot_yoga_layout*",
             "?*u32": "uint*", "?*u64": "ulong*", "?*f32": "float*", "?*const [4]u32": "uint*", "?*const [4]f32": "float*",
             "JsMeasureCallback": model["callbacks"]["ot_yoga_measure_callback"]["cs"], "JsDirtiedCallback": model["callbacks"]["ot_yoga_dirtied_callback"]["cs"]}
    for name, declaration in policy["declarations"].items():
        if name.startswith("otYoga"):
            continue  # Also type-checked directly against the actual C bridge.
        match = re.fullmatch(r"(?:pub )?export fn " + name + r"\((.*)\) (\w+)", declaration)
        require(match is not None, "Unsupported reviewed Zig declaration: " + name)
        result = types.get(match[2])
        args = []
        for param in match[1].split(",") if match[1] else []:
            pieces = param.strip().split(": ", 1)
            require(len(pieces) == 2 and pieces[1] in types, "Unsupported reviewed Zig parameter: " + param)
            args.append(types[pieces[1]])
        fn = model["functions"][name]
        require(result == fn["result"]["cs"] and args == [a["cs"] for a in fn["args"]], "Yoga C metadata disagrees with source signature: " + name)


def yoga_layout_probe(model, policy, scratch):
    r = model["records"]["ot_yoga_layout"]
    text = ['#include <stddef.h>', '#include <stdio.h>', '#include "packages/native/src/yoga-bridge.h"', '#define static_assert _Static_assert', '#include "packages/native/src/yoga-vocabulary.h"', f'#include "{HERE.parent / "yoga-abi.h"}"',
            '_Static_assert(sizeof(OTYogaLayout) == sizeof(ot_yoga_layout), "Yoga layout size");',
            '_Static_assert(_Alignof(OTYogaLayout) == _Alignof(ot_yoga_layout), "Yoga layout alignment");']
    for f in r["fields"]:
        text.append(f'_Static_assert(offsetof(OTYogaLayout, {f["name"]}) == offsetof(ot_yoga_layout, {f["name"]}), "Yoga field offset");')
        text.append(f'_Static_assert(__builtin_types_compatible_p(__typeof__(((OTYogaLayout*)0)->{f["name"]}), float), "Yoga field type");')
    for name, value in enumerate(("OK", "INVALID_ARGUMENT", "OUT_OF_MEMORY", "EXCEPTION", "POISONED", "BUSY", "DEPTH_LIMIT")):
        text.append(f'_Static_assert(OT_YOGA_{value} == {name}, "Yoga status value");')
    text.append('int main(void) {')
    for value in ("OK", "INVALID_ARGUMENT", "OUT_OF_MEMORY", "EXCEPTION", "POISONED", "BUSY", "DEPTH_LIMIT"):
        text.append(f'printf("OT_YOGA_{value} %u\\n", (unsigned)OT_YOGA_{value});')
    for name, native in policy["compilerConstants"].items():
        require(re.fullmatch(r"OT_YOGA_\w+", name) and re.fullmatch(r"YG\w+", native), "Unsupported Yoga constant mapping")
        text.append(f'printf("{name} %u\\n", (unsigned){native});')
    text.append('return 0; }')
    path = scratch / "yoga-layout.c"
    path.write_text("\n".join(text) + "\n")
    exe = scratch / "yoga-layout"
    run([os.environ.get("CC", "cc"), "-std=c11", "-Wall", "-Wextra", "-Werror", "-I" + str(scratch), str(path), "-o", str(exe)])
    return {name: {"type": "uint", "value": int(value)} for name, value in (line.split() for line in run([str(exe)]).splitlines())}


def generate(header, policy_path, scratch, source_archive=None):
    require(platform.system() == "Linux" and platform.machine() == "x86_64", "Only linux-x64 generation is reviewed")
    policy = json.loads(policy_path.read_text())
    clang = Clang()
    require(clang.text(clang.getClangVersion()) == "clang version 18.1.3 (https://github.com/llvm/llvm-project c13b7485b87909fcf739f62cfa382b55407433c0)", "Require pinned libclang 18.1.3 (NuGet 18.1.3.2)")
    model = normalize(clang, header)
    validate_policy(model, policy)
    model["constants"] = probe(model, header.resolve(), scratch)
    yoga_policy_path = policy_path.parent / "yoga-policy.json"
    yoga_header = policy_path.parent / "yoga-abi.h"
    yoga_policy = json.loads(yoga_policy_path.read_text())
    require(yoga_policy["sourceCommit"] == policy["sourceCommit"], "Mismatched standalone Yoga revision")
    source_archive = source_archive or policy_path.parent.parent / ".build_output/cache/58226a31d3ef1efaf2ad1319bc6843a64a6d7d7ce1c91c734aa448084dbc8917.source"
    source_audit(source_archive, policy, yoga_policy, scratch)
    yoga = normalize(clang, yoga_header, standalone=True)
    require(set(yoga["functions"]) == set(yoga_policy["declarations"]), "Missing/unused Yoga declaration policy")
    validate_policy(yoga, yoga_policy)
    yoga_signature_audit(yoga, yoga_policy)
    yoga["constants"] = probe(yoga, yoga_header.resolve(), scratch)
    yoga["constants"].update(yoga_layout_probe(yoga, yoga_policy, scratch))
    fingerprint = digest(b"\0".join([header.read_bytes(), policy_path.read_bytes(), yoga_policy_path.read_bytes(), yoga_header.read_bytes(), TARGET.encode(), policy["sourceCommit"].encode()] + [p.read_bytes() for p in sorted(HERE.glob("*.py"))]))
    combined = {key: {**model[key], **yoga[key]} for key in ("records", "functions", "callbacks", "constants")}
    files = emit(combined, {**policy, "enums": {**policy["enums"], **yoga_policy["enums"]}}, fingerprint)
    model["yoga"] = yoga
    files["abi-model.json"] = json.dumps({"target": TARGET, "sourceCommit": policy["sourceCommit"], "fingerprint": fingerprint, **model}, indent=2, sort_keys=True) + "\n"
    return files


def check_locked_identity(header, model, lock_path):
    # Self-consistent regenerated files are insufficient: the acquired library
    # still belongs to the published lock, not to an unreviewed changed header.
    lock = json.loads(lock_path.read_text())
    require(digest(header.read_bytes()) == lock["artifacts"]["linux-x64"]["header"]["sha256"], "Locked ABI header checksum mismatch; explicit pin required (check never rewrites)")
    require(model["sourceCommit"] == lock["sourceCommit"], "Locked ABI source commit mismatch; explicit pin required (check never rewrites)")
    require(model["target"] == TARGET == lock["generatedAbi"]["target"], "Locked ABI target mismatch; explicit pin required (check never rewrites)")
    require(model["fingerprint"] == lock["generatedAbi"]["fingerprint"], "Locked generated ABI fingerprint mismatch; explicit pin required (check never rewrites)")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--header", type=Path, default=ROOT / ".build_output/native/0.8.4/linux-x64/opentui.h")
    parser.add_argument("--policy", type=Path, default=HERE.parent / "abi-policy.json")
    parser.add_argument("--output", type=Path, default=ROOT / "Bbt.OpenTui/Interop/Generated")
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--source-archive", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="opentui-abi-", dir="/tmp/opencode") as scratch:
        files = generate(args.header, args.policy, Path(scratch), args.source_archive)
        expected = set(files)
        actual = {p.name for p in args.output.iterdir()} if args.output.exists() else set()
        if args.check:
            check_locked_identity(args.header, json.loads(files["abi-model.json"]), HERE.parent / "opentui.lock.json")
            require(actual == expected and all((args.output / n).read_bytes() == s.encode() for n, s in files.items()), "Stale generated ABI; explicit pin/generation required (check never rewrites)")
        else:
            require(not (actual - expected), "Unexpected generated files: " + str(actual - expected))
            args.output.mkdir(parents=True, exist_ok=True)
            for name, text in files.items():
                (args.output / name).write_text(text)
        print(f"ABI {'checked' if args.check else 'generated'}: {len(json.loads(files['abi-model.json'])['functions'])} functions, {len(json.loads(files['abi-model.json'])['records'])} records")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError) as error:
        raise SystemExit(str(error)) from error
