"""Check the ADR's exhaustive checked-ABI group counts against header AND library."""

from collections import Counter
from pathlib import Path
import re
import subprocess
import sys

if len(sys.argv) != 2:
    sys.exit("usage: python3 audit-exports.py <acquired-artifact-directory>")
directory = Path(sys.argv[1])
header = re.sub(r"/\*.*?\*/", "", (directory / "opentui.h").read_text(), flags=re.S)
declarations = re.findall(r"\b(ot_\w+)\s*\([^;{}]*\)\s*;", header)
symbols = {line.split()[-1] for line in subprocess.check_output(
    ["nm", "-D", "--defined-only", str(directory / "libopentui.so")], text=True).splitlines()}
checked = {name for name in symbols if name.startswith("ot_")}
if checked != set(declarations) or len(declarations) != len(checked):
    sys.exit(f"header/library mismatch: missing={set(declarations) - checked}, extra={checked - set(declarations)}")

prefixes = {
    "context": "ot_context_", "scene": "ot_scene_", "session": "ot_session_",
    "buffer": "ot_buffer_", "unicode": "ot_unicode_", "text": "ot_text_buffer_",
    "edit": "ot_edit_", "editor": "ot_editor_view_", "syntax": "ot_syntax_style_",
    "embedded": "ot_embedded_terminal_", "image": "ot_image_", "video": "ot_video_",
    "audio": "ot_audio_", "terminal": "ot_terminal_", "clipboard": "ot_clipboard_",
}
counts = Counter()
for name in checked:
    matches = [group for group, prefix in prefixes.items() if name.startswith(prefix)]
    if len(matches) != 1:
        sys.exit(f"unclassified/ambiguous checked export: {name}")
    counts[matches[0]] += 1
expected = dict(context=7, scene=54, session=50, buffer=20, unicode=3, text=25, edit=19,
                editor=16, syntax=5, embedded=15, image=17, video=11, audio=9, terminal=1, clipboard=18)
if counts != expected:
    sys.exit(f"ADR group inventory changed: {dict(counts)}")
for group in prefixes:
    print(f"{prefixes[group]}*: {counts[group]}")
print(f"PASS: {len(checked)} checked exports, every declaration matches a library symbol in exactly one ADR group")
