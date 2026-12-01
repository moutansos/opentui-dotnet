# Checked input parser evaluation — #94

OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked ABI 2.
Read alongside [ADR004](../plans/004-native-scene-architecture.md),
[Session ownership/output](CONTEXT-SESSIONS.md), and the [runtime guide](../Bbt.OpenTui/Runtime/README.md#keyboard-and-paste-input).

## Decision: retain Managed as the default

`TerminalInputOptions.ParserMode` selects `Managed` (default), `Native`
(experimental), or `Shadow` (Managed delivery with Native comparison). Keep both
implementations in this pin. This follows the pin's `OTUI_NATIVE_INPUT_PARSER`
default, but the decision also rests on observable .NET results: the shadow corpus
agrees on ordinary typing, slow DA1 startup, valid Kitty, focus and the tested mouse
path, and reports ordered key-vs-reply differences for unrecognized `CSI 99~` and
`CSI 98~`. Native also faults at the pinned associated-text field limit while
Managed can deliver more. The dedicated suite asserts differences for malformed
UTF-8 and timeout policy. These are material input contracts, not just differences
in string naming; a full-default switch/removal is not justified. This is a
targeted corpus plus scripted PTY evidence, not a broad field trial.

## Ownership and ingress

The generated declarations already contain `ot_session_input_feed`, `_expect`
and `_reset`. The checked wrapper uses the host's canonical ResourceContext
owner and actual Session. There is **no callback** in this checked ABI:
`opentui.h` and `context-input-abi.zig` use a caller-supplied record sink and payload
buffer. The adapter owns those arrays (64 records, 16 KiB), checks all returned
counts/ranges, translates after native returns, and copies raw bytes/text/partial
paste before the next call overwrites the arrays. No native address or span
escapes, and no timer, reader or finalizer calls native off-owner.

The Linux reader has one accepted 4 KiB copy in flight and waits off-owner for its
dispatch turn (not a presentation or output acknowledgement). Native bounded feeds
resume at `consumed`; a zero-consumed drain that produced records can make progress.
The host stops a feed segment before a later Escape so that an earlier DA1, Kitty
reply or focus report is processed in order before the next escape sequence.
Each segment is at most 128 input bytes. The unresolved wire suffix records only
bytes the native drain hasn't represented yet; it does not decide input framing.
That suffix supplies EOF completion and sequence-budget checks. `MaxPasteBytes`
is checked as fragments arrive; no fragments become application paste events.
The adapter faults on increased pinned `discarded` and on indicated key-text
truncation. Scanner limits do not imply a whole-Context or process memory budget.

`ot_session_input_feed` takes monotonic input nanoseconds and returns a deadline,
not a timer. Empty feed resolves due work; per-lane one-shot timers post to the
owner with versioned invalidation. A native timer wakeup feeds only the sampled
owner time. A positive remainder on early wakeup rounds up to whole milliseconds
for rearming; neither the Session clock nor the pending Escape expires early.
Managed also checks elapsed time at wakeup and rounds a positive remainder up
without restarting the recorded Escape interval. The owner samples the same
clock that armed the Managed timer. If the Escape and missing-DA1
backstop callbacks are both due, the backstop checks the recorded Managed deadline
before clearing startup expectations. It retires an already-due reply fragment
without consuming fresh typing; a prefix that is not yet due keeps its timer.
No synthetic byte or synthetic future time is fed at EOF. The adapter completes
just its unresolved suffix with the managed EOF rule; for a native paste it adds the remaining delimiter prefix to
the owned bytes and emits one `IsComplete == false` event. Stop, cancellation,
suspend and resume-end discard pending parser/timer/button state. Unlike Core's
`KEEP_REPLY` suspend policy, .NET intentionally doesn't carry a partial input unit
over the terminal lease fence established by #93. Cleanup does not feed/reset a
failed or cancelled Session. Borrowed open Sessions are reset before rehosting.
That includes a shadow parser that faulted and stopped comparing; a fresh host
samples the Session-lifetime discard counter before accepting its first input.

Shadow compares event descriptions in order, with eight-event lookahead and at
most 32 unmatched descriptions per lane after each bounded segment. It can pair
timed events reported on different owner turns; EOF/reset flushes unpaired work.
The public drain retains the most recent 64 differences and reports evictions.
Summaries include key/action/modifier/lock/metadata and raw/text SHA-256 fingerprints
(paste bytes are not retained by the comparator). Unaccepted segments are not
reported as a second application stream, including when a recovered EOF event
stops the primary lane before it delivers the rest of the suffix. The observation
lane never dispatches a control, key, focus, paste, or pointer event. A shadow-specific expected parser
error is reported and disables observation; the Managed lane continues unchanged.

## Protocol decisions and classified evidence

| Area | Classification and behavior |
| --- | --- |
| DA1 | **Fixed** startup-window bug. `OT_TERMINAL_REPLY_SENTINEL` publishes one `CSI c` at the end of the checked setup query packet. `OT_INPUT_EXPECT_SENTINEL` / `CURSOR_POSITION` control native deferral. Managed tracks the Escape deadline even while awaiting DA1: once due, a plausible prefix can continue as a reply, but an incompatible byte starts fresh input. After a valid string header, arbitrary body bytes cannot be distinguished from typing. The first classified DA1 ends host expectations before the following sequence, regardless of output pressure on the native control packet. Native accepts the ordered capability/control results separately. A backstop starts after setup delivery if no DA1 answers. Both parsers can still emit a genuinely timed-out lone Escape; during startup its following introducer can recover a reply, not literal report typing. |
| Key shape and metadata | **Adapted**. `Code` is the recognized terminal sequence code (as in Core `ParsedKey.code`), and `KeyCode` is the numeric key for Kitty (the reported number on `CSI u` even if the checked record canonicalizes a functional alias; a canonical number for event-type letter/tilde forms). `BaseLayoutCode` is optional, not shifted or inserted text. A surrogate or out-of-range optional scalar is `null` without rejecting the primary key. Both modes retain existing C# binding policy; Core's base-layout fallback in shortcut matching is not adopted here. |
| Ordinary and enhanced typing | **Fixed at adaptation**: distinguish CR from LF, including Alt+Linefeed, from the wire bytes; use the same .NET Shift/Caps/alternate synthesis for printable Kitty scalars (including Deseret, outside the pin's uppercase table). Synthesized Ctrl/Super/Hyper text remains suppressed, associated text is preserved unchanged, and releases have no insertable text. Kitty-only events still require negotiation; xterm `modifyOtherKeys` remains supported. The adapter prevents native `CSI 0c` from becoming a key and retains the C# legacy modifier bound on late CPR-like F3. |
| Terminal.app Option navigation | **Deliberate differential behavior**: the pin's `escapeByte` interprets `ESC B` / `ESC F` as legacy Option+Left/Right. Keep that navigation in opt-in Native mode because those bytes are an actual terminal encoding. They are indistinguishable from Alt+Shift+B/F on the wire, so preserve the existing Managed text interpretation (also Shadow's delivering lane). The focused Shadow trace reports exactly these two differences on the reviewed keyboard corpus. |
| Unknown/malformed sequences | **Deliberate experimental difference**: a native unknown CSI/SS3 or timed out partial CSI can be a reply/fragment rather than the managed `unknown` key or Escape/literal suffix. Native drops malformed `CSI 0u` into a reply and interprets an unrecognized Kitty event type as Press; Managed produces unknown. `CSI 1;n R` while native terminal Kitty is active is classified as CPR; Kitty sends F3 as `CSI 13~`. Native also labels unambiguous row/column reports outside expectations; the host does not send unrequested CPR to native capability control. #108 exposes complete unconsumed sequences to the raw input chain. |
| Input time/UTF-8 | **Pinned limitation / deliberate difference**: 20 ms native deadline versus configurable Managed Escape inactivity, and native can map malformed high-bit bytes to legacy eight-bit Alt before EOF. Incomplete UTF-8 remains pending without a timer and gets the C# EOF replacement rule. Mouse/Kitty/response recovery can depend on native's current feed buffer after a timeout (`input-parser.zig:batch_left`); equal-time valid chunk splits are tested, arbitrary delayed/nonstandard streams are not claimed equal. |
| ABI bounds/EOF | **Scoped adaptation**: no EOF signal, no pending-byte read, fixed 256-byte CSI/SS3 pending capacity, 4096-byte control-string storage, eight associated-text scalars (32 UTF-8 bytes). See `input-parser.zig` constants/`Fields` and native `flags.key_text_truncated`. Overflow counts and indicated truncation fault rather than silently losing application text. C# owned paste and EOF are preserved with the bounded unresolved-wire suffix, not with an extra delivering parser or modified native binary. |
| Mouse | **Adapted**: native `sgrMouse` subtracts one and saturates to u16; its record cannot say whether coordinates are cells or pixels. Core `rawMouseEvent` also passes zero-based numbers without converting units. Both .NET modes use the wire bytes for common C# range/drag/X10-release normalization and explicitly declared pixel units. Pixel `X/Y = floor((wire - 1) / cellSize)`, `Pixels = wire - 1`; X10 stays cell-based. Button extension bit 128 gives `8 + (code & 3)`. The pin tracks only the first three held buttons and can infer an X10 release button; C# preserves unidentified X10 release and tracks extended presses too. Malformed SGR/zero/wheel-release reports do not route; Native can classify malformed reports as internal replies. |
| 1016 activation | **Not available in this checked ABI**. `terminal.zig:setMouseMode` explicitly documents that pixel mode cannot be enabled by the higher levels and emits 1006 only. The `OT_CAP_SGR_PIXELS` bit and `OT_CONTROL_QUERY_PIXEL_RESOLUTION` are feature/geometry observations, not a checked SET mode or a report-unit discriminator. DEC 1016 input is therefore supported only with explicit caller-provided cell dimensions from a source already sending it. No unmanaged terminal writes or implied emulator support. |

An outstanding pixel query adds `REPLIES`. Outside the DA1 window the host
scopes the native `SENTINEL` hint to an unresolved numeric OSC during a color
query or a possible pixel CSI, including a bare introducer; the checked parser
still frames each unit.
If ABI 2 splits a numeric OSC without a semicolon into a fragment and a key
record for the actual adjacent BEL or ST, the adapter joins those checked
records so applications get the complete OSC once. During a color or startup
query the candidate ST can cross the ordinary Escape deadline; only the actual
adjacent backslash can complete it. A pixel or DA1 timeout does not release a
candidate while the color response window is still open. The pending bytes and the
combined size use the existing sequence limits. The pin's deferred OSC parser
allows at most seven bytes before the delimiter; the supported query command
numbers fit that prefix. Managed also defers potential
reply prefixes within the active query windows. A lone Escape still expires
at the normal key deadline; the following introducer can recover the awaited
reply. Startup OSC 10/11 reserve their own response window even when DA1
expectations are disabled.

EOF discards incomplete outstanding color and pixel reply prefixes, including
units recovered after a delivered Escape. The fallback still delivers a lone
Escape and unresolved ordinary key or UTF-8 bytes under the normal EOF rules.

After framing, the host recognizes the pinned Core capability query signatures
before asking the native scanner to process them. Unrelated OSC 99 metadata,
OSC 7501 status reports, and XTGETTCAP replies outside Ms/RGB/Tc do not reach the
native scanner. Host replies take priority in all three parser modes; Shadow
still invokes application handlers only from the Managed lane.

## Verification

`python3 native/FrameVerifier/verify.py` uses the pinned real library across JIT,
trimmed self-contained JIT and NativeAOT. It runs both original parser suites for
Managed and Native through exact production wrappers and Sessions, plus shared
headless-host cases for Managed, Native and Shadow (DA1 split/combined, actual
output-pressure reply/focus retry, EOF, cancellation, suspend/resume and real
presented pointer hits). The existing PTY checks remain, and a separate real PTY
scripts persistent split replies, Kitty typing and termios/alternate-screen
restoration under all three parser selections. The PTY peer is scripted, not a
terminal emulator, and does not test activating 1016 or physical pixel support.

On Linux x64/glibc with .NET SDK 10.0.114, FrameVerifier passed **215 cases per
execution mode**, plus all PTY checks above. The Session, Owner and Scene
verifiers passed under JIT/trimmed JIT/NativeAOT (177 assertions, 169 assertions
and 48 cases per mode, respectively); the raw ABI gate passed in all three modes.
The offline native CI check verified the unchanged lock/source/header/assets and
passed 155 acquisition assertions without fixture HTTP requests. Local logs:
`/tmp/opencode/issue94/`.

No native pin/ABI/export policy was changed. No full sandbox, package or #104
cutover is claimed. The full test and sandbox projects still stop at unmigrated
`YogaDimension` and legacy renderable geometry/selection/paint overrides. No
new support is claimed for 1015, theme/image processing, split-footer or terminal
extensions outside the exercised corpus.

### PR #151 review regressions

The tests-only snapshot against `392edc8` reproduced the reported timing, key,
DA1 typing and interrupted-EOF regressions; native DA1 typing was the passing
control. The fixed `FrameVerifier` passed **224 cases per mode** on JIT, trimmed
JIT and NativeAOT. Its real PTY startup peer now checks both fresh typing after
an incompatible delayed prefix and successful delayed continuation before DA1,
in Managed, Native and Shadow, with exact termios restoration. Logs:
`/tmp/opencode/issue94-review-baseline.rQzgSI/results.log` and
`/tmp/opencode/issue94-review-fixes/frame-matrix-final.log`.

The next tests-only snapshot against `30cc1e9` failed both Managed and Shadow
co-due backstop and early Escape cases; the young-prefix, native same-clock
rehosting and Shadow interrupted-EOF controls passed. With the timer fixes,
FrameVerifier passed **231 cases per mode** on JIT, trimmed JIT and NativeAOT,
including the complete real PTY checks. Logs:
`/tmp/opencode/issue94-rereview-baseline.Hf9Rj7/results.log` and
`/tmp/opencode/issue94-rereview-fixes/frame-matrix.log`.
