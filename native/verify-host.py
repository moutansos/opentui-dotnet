"""Exercise production CliRenderer cancellation/failure and restoration using a real PTY."""
import fcntl
import argparse
import os
import pty
import re
import select
import struct
import subprocess
import termios
import tempfile
import time

modes = ("cancel", "fail", "input", "input-delayed", "input-invalid", "protocol", "menu", "menu-stop", "menu-editor-stop", "menu-animation-stop", "menu-select", "editor")
modes += ("split-mode", "streaming-footer", "palette", "palette-native", "palette-shadow", "timeline", "post-processing", "rendering-diagnostics")
# Repeat early shutdown because it races constructor dispatch, capture and capability queries.
modes += ("unicode-early-stop", "diagnostics-early-stop") * 5
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("executable")
parser.add_argument("--executable-arg", action="append", default=[], help="Prefix each invocation (e.g. --executable-arg=--sandbox for the source-linked catalog).")
parser.add_argument("--case", action="append", choices=tuple(dict.fromkeys(modes)), help="Select cases for a source-linked subset; default runs every case.")
args = parser.parse_args()
command = [os.path.abspath(args.executable), *args.executable_arg]
selected = modes if args.case is None else tuple(mode for mode in modes if mode in args.case)
if any(case in selected for case in ("menu-select", "menu-editor-stop", "menu-animation-stop")):
    # Discover the actual menu order and use its real navigation or numeric shortcuts.
    demo_ids = [line.split()[0] for line in subprocess.run([*command, "--list"], capture_output=True, text=True, check=True, timeout=15).stdout.splitlines() if line.strip()]


def shortcut(demo_id):
    row = demo_ids.index(demo_id)
    assert row < 9, f"No numeric shortcut for {demo_id!r}"
    return str(row + 1).encode()


def overlay_title_at(output, row):
    # Match a row's cursor move, then no intervening absolute move before the title.
    return re.search(rb"\x1b\[%d;\d+H(?:(?!\x1b\[\d+;\d+H)[^\r\n])*?Debug Information" % row, output)


for mode in selected:
    split = mode in ("split-mode", "streaming-footer")
    palette_case = mode in ("palette", "palette-native", "palette-shadow")
    diagnostics = mode == "rendering-diagnostics"
    negotiate_focus = mode == "split-mode"
    master, slave = pty.openpty()
    process = None
    scratch = tempfile.TemporaryDirectory(prefix="opentui-diagnostics-pty-", dir="/tmp/opencode") if diagnostics else None
    try:
        rows, columns = (10, 42) if split else (24, 80)
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", rows, columns, 0, 0))
        before = termios.tcgetattr(slave)
        before_flags = fcntl.fcntl(slave, fcntl.F_GETFL)
        arguments = {
            "cancel": ["--host-check", "--interactive"],
            "fail": ["--host-check", "--interactive", "--fail-handler"],
            "input": ["--input-check"],
            "input-delayed": ["--input-check"],
            "input-invalid": ["--input-check"],
            "protocol": ["--protocol-check", "--verify"],
            "palette": ["--palette-check", "--verify"],
            "palette-native": ["--palette-check", "--verify", "--native-input"],
            "palette-shadow": ["--palette-check", "--verify", "--shadow-input"],
            "menu": [],
            "menu-stop": [],
            "menu-editor-stop": [],
            "menu-animation-stop": [],
            "menu-select": [],
            "editor": ["--demo", "editable-wrapped-text", "--interactive"],
            "timeline": ["--demo", "timeline", "--interactive"],
            "post-processing": ["--demo", "post-processing", "--interactive"],
            "rendering-diagnostics": ["--demo", "native-diagnostics", "--interactive"],
            "split-mode": ["--split-mode"],
            "streaming-footer": ["--streaming-footer"],
            "unicode-early-stop": ["--demo", "unicode-cells-and-inspection", "--interactive"],
            "diagnostics-early-stop": ["--demo", "native-diagnostics", "--interactive"],
        }[mode]
        env = {**os.environ, "TERM": "xterm-256color"}
        if split or palette_case or mode in ("timeline", "post-processing", "rendering-diagnostics"):
            # The fixture is the terminal endpoint, not the developer's surrounding tmux/SSH session.
            terminal_hints = {"TMUX", "TMUX_PANE", "TERM_PROGRAM", "TERM_PROGRAM_VERSION", "COLORTERM",
                              "STY", "ZELLIJ", "ZELLIJ_SESSION_NAME", "ZELLIJ_PANE_ID",
                              "SSH_CONNECTION", "SSH_CLIENT", "SSH_TTY", "MOSH_CONNECTION"}
            env = {key: value for key, value in env.items() if key not in terminal_hints and not key.startswith("OPENTUI_")}
        if palette_case or mode == "post-processing":
            env["COLORTERM"] = "truecolor"
        if diagnostics:
            env.pop("OTUI_SHOW_STATS", None)  # The demo, not process startup, enables the overlay in this case.
        process = subprocess.Popen(
            command + arguments,
            stdin=slave, stdout=slave, stderr=subprocess.PIPE,
            env=env, cwd=scratch.name if scratch else None,
        )
        output = bytearray()
        saw_raw = False
        sent_input = False
        next_input = None
        sent_stop = False
        select_stage = 0
        menu_marks = 0
        timeline_stage = "first return"
        timeline_second_pause = False
        timeline_check_at = 0
        timeline_baseline = (0, 0, 0)
        timeline_pause_marks = 0
        timeline_paused_ms = 0
        post_stage = 0
        post_offset = 0
        diagnostics_stage = 0
        diagnostics_offset = 0
        early_stop = mode.endswith("early-stop")
        replied = False
        palette_stage = 0
        theme_query = b"\x1b]10;?\x07\x1b]11;?\x07"
        deadline = time.monotonic() + 15
        while process.poll() is None:
            assert time.monotonic() < deadline, (mode, "Host failed to shut down", select_stage, timeline_stage,
                                                post_stage, diagnostics_stage, bytes(output[-3000:]))
            current = termios.tcgetattr(slave)
            saw_raw |= not bool(current[3] & (termios.ICANON | termios.ECHO))
            if select.select([master], [], [], 0.001 if early_stop else 0.02)[0]:
                output.extend(os.read(master, 65536))
            # Raw mode precedes alternate-screen output. Stop as soon as we observe
            # the mode this case checks for restoration, without waiting for a frame.
            if early_stop and saw_raw and not sent_stop and b"\x1b[?1049h" in output:
                os.write(master, b"\x03")
                sent_stop = True
            if split and not replied and b"\x1b[?1004$p" in output and b"\x1b[c" in output:
                replied = True
                focus_reply = b"\x1b[?1004;2$y" if negotiate_focus else b""
                os.write(master, b"\x1b[2;1R" + focus_reply + b"\x1b[1;1R\x1b[1;1R\x1b[?1;2c")
            if mode == "split-mode" and b"Styled scrollback" in output and b"\x1b[?1004h" in output and not sent_input:
                os.write(master, b" ")
                sent_input = True
            if not sent_stop and ((mode == "split-mode" and b"A captured stdout line" in output) or
                                  (mode == "streaming-footer" and b"scrollback-line-16" in output)):
                os.write(master, b"q")
                sent_stop = True
            if mode == "protocol" and not replied and b"\x1b[?u" in output:
                # Act as a kitty-compatible terminal: answer the startup queries, fragmented, including
                # the three cursor reports, so negotiation runs through the real stdin source.
                replied = True
                for value in b"\x1b[?1004;1$y\x1b[?2004;2$y\x1b[1;1R\x1b[1;1R\x1b[1;1R\x1bP>|fake-term 1.0\x1b\\\x1b[?0u":
                    os.write(master, bytes([value]))
                    time.sleep(0.001)
            if mode == "protocol" and replied and not sent_input and b"\x1b[>7u" in output and b"\x1b[?1004h" in output:
                sent_input = True
                restores_before = output.count(b"\x1b[?1006h")
                for value in b"\x1b[97;5u\x1b[97;5:3u\x1b[<0;3;2M\x1b[<0;3;2m\x1b[<65;1;1M\x1b[O\x1b[I":
                    os.write(master, bytes([value]))
                    time.sleep(0.002)
                next_input = time.monotonic() + 0.3
            if palette_case and palette_stage == 0 and theme_query in output:
                palette_stage = 1
                os.write(master, b"\x1b]10;#dddddd\x07\x1b]11;rgb:0/0/")
                time.sleep(0.045)  # Exceeds the ordinary Escape timeout in either parser.
                os.write(master, b"0\x1b\\\x1b[?1;2c")
            if palette_case and palette_stage == 1 and b"\x1b[14t" in output and b"\x1b]19;?\x07" in output:
                palette_stage = 2
                for index in range(4):
                    assert output.count(f"\x1b]4;{index};?\x07".encode()) == 1, output
                for fragment in (b"\x1b[", b"4;480;800t\x1b]", b"104\x1b", b"\\\x1b]"):
                    os.write(master, fragment)
                    time.sleep(0.045)
                answers = b"4;0;#123456\x07\x1b]4;1;#440000\x07\x1b]4;2;rgb:0/8/0\x1b\\\x1b]4;3;#550099\x07"
                answers += b"\x1b]10;#dddddd\x07\x1b]11;#000000\x1b\\"
                for code in (12, 13, 14, 15, 16, 17, 19):
                    answers += f"\x1b]{code};#112233\x07".encode()
                os.write(master, answers)
            if palette_case and palette_stage == 2 and b"#123456" in output:
                palette_stage = 3
                theme_queries_before = output.count(theme_query)
                # Both late native capability replies and the theme update are private to the host.
                os.write(master, b"\x1b]99;i=app:p=title;2031;2$y\x07\x1b[?2031;2$y\x1b]7501;?:states=idle,working\x07\x1b[?997;1n\x1b]777;opentui-fixture\x1b\\")
            if palette_case and palette_stage == 3 and output.count(theme_query) > theme_queries_before:
                palette_stage = 4
                os.write(master, b"\x1b]10;#222222\x07\x1b]11;#ffffff\x1b\\")
            ready = b"Input ready" if mode.startswith("input") else b"Sandbox" if mode.startswith("menu") else b"edit buffer" if mode == "editor" else None
            if ready and ready in output and not sent_input:
                sent_input = True
                if mode in ("input", "input-delayed"):
                    # Exercise the real byte source, including multibyte scalars, modified navigation,
                    # and bracketed paste split inside Unicode and both delimiters.
                    for value in ("A界\x1b[1;2B\x1b[200~paste😀\x1b[201~" + ("\r" if mode == "input" else "")).encode():
                        os.write(master, bytes([value]))
                        time.sleep(0.002)
                    if mode == "input-delayed":
                        next_input = time.monotonic() + 0.3
                elif mode == "input-invalid":
                    os.write(master, b"wrong")
                    next_input = time.monotonic() + 0.3
                elif mode == "menu":
                    os.write(master, b"\x1b[Bq")
                elif mode == "menu-stop":
                    os.write(master, b"\x1b[B\x03\x1b[" + b"1" * 300)
                elif mode == "menu-editor-stop":
                    os.write(master, shortcut("editable-wrapped-text"))
                elif mode == "menu-animation-stop":
                    os.write(master, shortcut("bouncing-balls"))
                elif mode == "menu-select":
                    os.write(master, b"\x1b[H" + b"\x1b[B" * demo_ids.index("select-menu") + b"\r")
                else:
                    os.write(master, "\x1b[200~界😀\x1b[201~".encode())
                    time.sleep(0.15)
                    os.write(master, b"\x1b")
            if next_input is not None and time.monotonic() >= next_input:
                os.write(master, b"\r")
                next_input = None
                deadline = time.monotonic() + 3 # A delayed submit must validate, not pass on 10s cancellation.
            # The select demo: j j Shift+Down reach index 7; f blurs, so k is ignored; f refocuses; w wraps;
            # j moves to Tools and Enter activates it. Activation recolours the whole status line, so its
            # text is rewritten contiguously. Then d and s toggle display options, and q returns to a rebuilt menu.
            if mode == "menu-select" and select_stage == 0 and b"Key Controls" in output:
                select_stage = 1
                os.write(master, b"jj\x1b[1;2Bfkfwj\r")
            if mode == "menu-select" and select_stage == 1 and b"ACTIVATED: Tools (tools)" in output:
                select_stage = 2
                os.write(master, b"ds")
            if mode == "menu-select" and select_stage == 2 and b"Scroll indicator disabled" in output:
                select_stage = 3
                menu_marks = output.count(b"Sandbox")
                os.write(master, b"q")
            if mode == "menu-select" and select_stage == 3 and output.count(b"Sandbox") > menu_marks:
                select_stage = 4
                os.write(master, b"q")
            if mode == "timeline":
                if not replied and b"\x1b[c" in output:
                    replied = True
                    os.write(master, b"\x1b[1;1R\x1b[1;1R\x1b[1;1R\x1b[?1;2c")
                now = time.monotonic()
                counts = (output.count("◆".encode()), output.count(b"Outbound"), output.count(b"Returning"))
                marker_count, outbound, returning = counts
                if timeline_stage in ("first return", "resumed return") and returning > timeline_baseline[2]:
                    assert marker_count > 2 and outbound > 0, "Timeline did not animate the marker"
                    timeline_second_pause = timeline_stage == "resumed return"
                    os.write(master, b" ")
                    timeline_stage = "waiting for pause"
                elif timeline_stage == "waiting for pause":
                    paused = re.findall(rb"Paused at ([0-9]+) ms", output)
                    if len(paused) > timeline_pause_marks:
                        timeline_pause_marks = len(paused)
                        timeline_paused_ms = int(paused[-1])
                        assert 900 <= timeline_paused_ms < 1200, ("Did not pause near the start of Returning", timeline_paused_ms)
                        timeline_stage = "paused"
                        timeline_baseline = counts
                        timeline_check_at = now + 1.0  # Longer than one (900 ms) leg of the demo.
                elif timeline_stage == "paused":
                    assert counts == timeline_baseline, ("Timeline changed while paused", counts, timeline_baseline)
                    if now >= timeline_check_at:
                        if timeline_second_pause:
                            os.write(master, b"r")
                            timeline_stage = "restarted outbound"
                            # An ordinary resume cannot reach the 1800 ms wrap within this window.
                            timeline_check_at = now + min(0.60, (1800 - timeline_paused_ms) / 1000 - 0.05)
                        else:
                            os.write(master, b" ")
                            timeline_stage = "resumed outbound"
                elif timeline_stage == "resumed outbound" and outbound > timeline_baseline[1]:
                    timeline_stage = "resumed return"
                elif timeline_stage == "restarted outbound":
                    assert now < timeline_check_at, ("R did not start a fresh outbound leg while paused", output[-800:])
                    if outbound > timeline_baseline[1]:
                        timeline_stage = "restarted return"
                elif timeline_stage == "restarted return" and returning > timeline_baseline[2]:
                    os.write(master, b"q")
                    timeline_stage = "quit"
            if mode == "post-processing" and post_stage < 4:
                # Rainbow applies a different SGR to adjacent glyphs. Strip controls
                # to verify the label, then check that colors actually reached output.
                recent = output[post_offset:]
                text = re.sub(rb"\x1b\[[0-?]*[ -/]*[@-~]", b"", recent)
                labels = (b"Rainbow + scanlines", b"Cloud shadows", b"Sepia", b"Native colors")
                if labels[post_stage] in text:
                    if post_stage == 0:
                        colors = set(re.findall(rb"38;2;([\d;]+)m", recent))
                        assert len(colors) > 4, ("Rainbow colors missing from native output", recent)
                    post_stage += 1
                    post_offset = len(output)
                    os.write(master, b"q" if post_stage == 4 else b" ")
            if diagnostics:
                if not replied and b"\x1b[c" in output:
                    replied = True
                    os.write(master, b"\x1b[1;1R\x1b[1;1R\x1b[1;1R\x1b[?1;2c")
                recent = output[diagnostics_offset:]
                # At 80x24 the bottom-right title is on row 14; top-right is row 3.
                if diagnostics_stage == 0 and overlay_title_at(recent, 14):
                    diagnostics_stage, diagnostics_offset = 1, len(output)
                    os.write(master, b"c")
                elif diagnostics_stage == 1 and overlay_title_at(recent, 3):
                    diagnostics_stage, diagnostics_offset = 2, len(output)
                    os.write(master, b"o")
                elif diagnostics_stage == 2 and b"hidden" in recent:
                    diagnostics_stage, diagnostics_offset = 3, len(output)
                    os.write(master, b"f")
                elif diagnostics_stage == 3 and re.search(rb"Native frames: [1-9][\d,]*", recent) and b"Full repaint requested" in recent:
                    assert b"Debug Information" not in recent, "Disabled overlay appeared in the forced repaint"
                    diagnostics_stage, diagnostics_offset = 4, len(output)
                    os.write(master, b"h")
                elif diagnostics_stage == 4:
                    files = os.listdir(scratch.name)
                    if not files:
                        continue
                    assert len(files) == 1 and re.fullmatch(r"hitgrid_\d+\.txt", files[0]), files
                    with open(os.path.join(scratch.name, files[0]), "rb") as dump:
                        grid = dump.read().splitlines()
                    if not grid:  # Creation precedes the native buffered flush.
                        continue
                    assert len(grid) == rows and all(len(line) == columns and re.fullmatch(rb"[.0-9]+", line) for line in grid), grid
                    assert len(set(b"".join(grid)) - {ord(".")}) > 1, "Presented panel and text tokens were missing"
                    diagnostics_stage = 5
                    os.write(master, b"q")
            if not sent_stop and ((mode == "menu-editor-stop" and b"edit buffer" in output) or
                                  (mode == "menu-animation-stop" and b"bounces" in output)):
                os.write(master, b"\x03")
                sent_stop = True
        while select.select([master], [], [], 0)[0]:
            output.extend(os.read(master, 65536))
        error = process.stderr.read().decode()
        if mode == "input-invalid":
            assert process.returncode == 1 and "Unexpected input:" in error, error
        else:
            assert process.returncode == 0, (mode, error, bytes(output[-3000:]))
        assert termios.tcgetattr(slave) == before, "Host failed to restore stdin termios"
        assert fcntl.fcntl(slave, fcntl.F_GETFL) == before_flags, "Host changed shared terminal descriptor flags"
        if split:
            assert sent_stop and replied, (mode, "Split footer did not complete its input/output exchange", output)
            assert b"\x1b[?1049" not in output, "Split footer switched away from the main screen"
            cleared = output.rfind(b"\x1b[r\x1b[0m")
            assert cleared >= 0 and b"\x1b[J" in output[cleared:], (mode, "Footer was not cleared", output)
            restore = output[cleared:]
            for number in (1000, 1002, 1003, 1006, 2004, 2031):
                control = f"\x1b[?{number}".encode()
                assert control + b"h" in output[:cleared], (mode, "Mode was not enabled", number, output)
                assert control + b"l" in restore, (mode, "Mode restoration missing", number, restore)
            if negotiate_focus:
                assert b"\x1b[?1004h" in output[:cleared] and b"\x1b[?1004l" in restore, (mode, "Negotiated focus mode was not enabled and restored", restore)
            else:
                assert b"\x1b[?1004h" not in output and b"\x1b[?1004l" not in output, (mode, "Unnegotiated focus mode changed", output)
            assert b"\x1b[?25h" in restore, (mode, "Cursor restoration missing", restore)
            if mode == "streaming-footer":
                limit = 0
                for line in range(1, 17):
                    marker = f"scrollback-line-{line:02}".encode()
                    offset = output.find(marker, limit)
                    assert offset >= limit and output.count(marker) == 1, (mode, marker, output)
                    if line > 1:
                        anim = b"FOOTER-ALPHA" if line % 2 == 0 else b"FOOTER-BRAVO"
                        assert anim in output[limit:offset], (mode, "Missing intervening footer animation", line, output[limit:offset])
                    limit = offset + len(marker)
                assert b"\x1b[1;7r" in output, (mode, "Scrollback did not overflow the bounded upper region", output)
                assert b"\x1b[8;1H\x1b[J" in restore, (mode, "Shutdown did not clear just the footer", restore)
        else:
            assert b"\x1b[?1049h" in output, "Native alternate screen setup missing"
            assert b"\x1b[?1049l" in output, "Native alternate screen restoration missing"
        if mode != "fail":
            assert saw_raw, "Input reader never entered raw mode"
            # Native diff output can skip unchanged cells and insert cursor moves mid-word.
            # The sandbox independently verifies the complete updated native frame.
            if mode == "cancel":
                assert b"Background dispa" in output and b"ch completed" in output, output
            if ready:
                assert sent_input, "Keyboard-driven screen never became ready"
            if mode == "protocol":
                assert sent_input, "Kitty keyboard/focus negotiation never reached the terminal"
                assert output.count(b"\x1b[?1006h") > restores_before, "Focus-in did not restore terminal modes"
                for restore in (b"\x1b[<u", b"\x1b[?1000l", b"\x1b[?1006l", b"\x1b[?1004l"):
                    assert restore in output, f"Terminal mode not restored: {restore!r}"
            if palette_case:
                assert palette_stage == 4 and b"#123456" in output and b"800x480" in output, (mode, palette_stage, output)
            if mode == "menu-select":
                assert select_stage == 4, f"Select demo flow stopped at stage {select_stage}"
            if mode == "timeline":
                assert timeline_stage == "quit", f"Timeline keyboard flow stopped during {timeline_stage}"
            if mode == "post-processing":
                assert post_stage == 4, f"Post-processing keyboard flow stopped at stage {post_stage}"
            if diagnostics:
                assert diagnostics_stage == 5, f"Rendering diagnostics keyboard flow stopped at stage {diagnostics_stage}"
            if mode in ("menu-editor-stop", "menu-animation-stop") or early_stop:
                assert sent_stop, "Demo never received Ctrl+C"
        print(f"Host PTY {mode} restoration passed")
    finally:
        if process is not None and process.poll() is None:
            process.kill()
            process.wait()
        os.close(slave)
        os.close(master)
        if scratch:
            scratch.cleanup()
