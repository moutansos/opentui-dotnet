"""Minimal libclang C API adapter. No C declaration or layout parsing here."""
import ctypes as C
import hashlib
import os
from pathlib import Path


class String(C.Structure):
    _fields_ = [("data", C.c_void_p), ("flags", C.c_uint)]


class Cursor(C.Structure):
    _fields_ = [("kind", C.c_uint), ("xdata", C.c_int), ("data", C.c_void_p * 3)]


class Type(C.Structure):
    _fields_ = [("kind", C.c_uint), ("data", C.c_void_p * 2)]


class Location(C.Structure):
    _fields_ = [("data", C.c_void_p * 2), ("integer", C.c_uint)]


class Clang:
    def __init__(self):
        from toolchain import LIBRARY, LIBRARY_SHA256
        path = os.environ.get("LIBCLANG_PATH", str(LIBRARY))
        if not Path(path).is_file():
            raise ValueError("Pinned libclang missing. Run explicitly: python3 native/AbiGenerator/toolchain.py (or set LIBCLANG_PATH)")
        if hashlib.sha256(Path(path).read_bytes()).hexdigest() != LIBRARY_SHA256:
            raise ValueError("Pinned libclang binary checksum mismatch")
        self.lib = C.CDLL(path)
        def bind(name, result, *args):
            fn = getattr(self.lib, name)
            fn.restype, fn.argtypes = result, args
            setattr(self, name.removeprefix("clang_"), fn)
        bind("clang_getCString", C.c_char_p, String)
        bind("clang_disposeString", None, String)
        bind("clang_getClangVersion", String)
        bind("clang_createIndex", C.c_void_p, C.c_int, C.c_int)
        bind("clang_disposeIndex", None, C.c_void_p)
        bind("clang_parseTranslationUnit", C.c_void_p, C.c_void_p, C.c_char_p, C.POINTER(C.c_char_p), C.c_int, C.c_void_p, C.c_uint, C.c_uint)
        bind("clang_disposeTranslationUnit", None, C.c_void_p)
        bind("clang_getTranslationUnitCursor", Cursor, C.c_void_p)
        self.visitor = C.CFUNCTYPE(C.c_uint, Cursor, Cursor, C.c_void_p)
        bind("clang_visitChildren", C.c_uint, Cursor, self.visitor, C.c_void_p)
        bind("clang_getCursorSpelling", String, Cursor)
        bind("clang_getCursorKindSpelling", String, C.c_uint)
        bind("clang_isAttribute", C.c_uint, C.c_uint)
        bind("clang_getCursorType", Type, Cursor)
        bind("clang_getTypedefDeclUnderlyingType", Type, Cursor)
        bind("clang_getCanonicalType", Type, Type)
        bind("clang_getTypeSpelling", String, Type)
        bind("clang_getTypeKindSpelling", String, C.c_uint)
        bind("clang_getTypeDeclaration", Cursor, Type)
        bind("clang_getPointeeType", Type, Type)
        bind("clang_getArrayElementType", Type, Type)
        bind("clang_getArraySize", C.c_longlong, Type)
        bind("clang_getResultType", Type, Type)
        bind("clang_getNumArgTypes", C.c_int, Type)
        bind("clang_getArgType", Type, Type, C.c_uint)
        bind("clang_getFunctionTypeCallingConv", C.c_uint, Type)
        bind("clang_isFunctionTypeVariadic", C.c_uint, Type)
        bind("clang_isConstQualifiedType", C.c_uint, Type)
        bind("clang_Type_getSizeOf", C.c_longlong, Type)
        bind("clang_Type_getAlignOf", C.c_longlong, Type)
        bind("clang_Cursor_getOffsetOfField", C.c_longlong, Cursor)
        bind("clang_Cursor_isBitField", C.c_uint, Cursor)
        bind("clang_isCursorDefinition", C.c_uint, Cursor)
        bind("clang_getCursorLocation", Location, Cursor)
        bind("clang_Location_isFromMainFile", C.c_int, Location)
        bind("clang_Cursor_isMacroFunctionLike", C.c_uint, Cursor)
        bind("clang_getNumDiagnostics", C.c_uint, C.c_void_p)
        bind("clang_getDiagnostic", C.c_void_p, C.c_void_p, C.c_uint)
        bind("clang_getDiagnosticSeverity", C.c_uint, C.c_void_p)
        bind("clang_formatDiagnostic", String, C.c_void_p, C.c_uint)
        bind("clang_disposeDiagnostic", None, C.c_void_p)

    def text(self, value):
        result = self.getCString(value).decode()
        self.disposeString(value)
        return result

    def children(self, cursor):
        result = []
        @self.visitor
        def visit(child, parent, data):
            result.append(child)
            return 1  # CXChildVisit_Continue: recurse only explicitly.
        self.visitChildren(cursor, visit, None)
        return result

    def name(self, cursor):
        return self.text(self.getCursorSpelling(cursor))

    def kind(self, cursor):
        return self.text(self.getCursorKindSpelling(cursor.kind))

    def parse(self, path):
        args = ["-x", "c", "-std=c11", "-target", "x86_64-unknown-linux-gnu", "-Werror"]
        encoded = [s.encode() for s in args]
        index = self.createIndex(0, 0)
        unit = self.parseTranslationUnit(index, os.fsencode(path), (C.c_char_p * len(encoded))(*encoded), len(encoded), None, 0, 1)
        if not unit:
            self.disposeIndex(index)
            raise ValueError("libclang could not parse header")
        try:
            for i in range(self.getNumDiagnostics(unit)):
                diagnostic = self.getDiagnostic(unit, i)
                try:
                    if self.getDiagnosticSeverity(diagnostic) >= 2:
                        raise ValueError(self.text(self.formatDiagnostic(diagnostic, 0)))
                finally:
                    self.disposeDiagnostic(diagnostic)
            yield self.getTranslationUnitCursor(unit)
        finally:
            self.disposeTranslationUnit(unit)
            self.disposeIndex(index)
