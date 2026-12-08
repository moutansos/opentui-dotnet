# Bbt.OpenTui.Testing

Test a real OpenTUI application tree without a terminal or an assertion framework.
Install `Bbt.OpenTui.Testing` **0.2.0** from the same feed as the matching
`Bbt.OpenTui` **0.2.0**. Testing depends on that exact managed version, which
provides the OpenTUI **0.8.4** checked ABI 2 libraries for its Linux runtime targets. Testing
contains no native library. Use .NET 10. The main package's native notices and
corresponding-source/relink information apply to its native payload.

## Application test without a terminal

Put this in a .NET 10 console project's `Program.cs` after adding the Testing
package, or move the body into an async test in your own test framework. It
mounts and focuses a real input field, edits through terminal input, and checks
the native presentation. The package verifier compiles and runs this example.

<!-- package-verifier-sample -->
```csharp
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Testing;

await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 24, Height = 3 });
using FrameRecorder recorder = new(test);
recorder.Start();

await test.DispatchAsync(() =>
{
    InputRenderable input = new(test.Renderer.Context);
    test.Renderer.Root.Add(input);
    input.Focus();
});
FrameSnapshot before = await test.RenderOnceAsync();

await test.Keyboard.TypeTextAsync("Hi界");
await test.Keyboard.PressKeyAsync("left");
await test.Keyboard.PressKeyAsync("backspace");
FrameSnapshot after = await test.WaitForFrameAsync(frame => frame.GetText(0, 0, 3) == "H界");

recorder.Stop();
if (!after[2, 0].IsContinuation || before.Diff(after).Count == 0 || recorder.Frames.Count < 2)
    throw new InvalidOperationException("Expected a recorded edit containing a double-width character.");
```

## Renderer and clock

- `CreateAsync` starts a real `CliRenderer`, including its first presentation.
  The defaults are 80 columns × 24 rows and 10 scheduled attempts per simulated
  second (`TargetFps` accepts 1–1000). Dimensions must be positive and fit the
  native Context's cell limit (1,000,000 cells). Default sizes are independent of
  the environment. Terminal setup, stdio capture, raw mode on process stdin and
  signal registrations are skipped.
- The test owns the renderer, Session and tree. Use `await using`; disposal stops
  and joins the run and disposes the tree. Unobserved run errors surface during
  disposal. An independent returned snapshot survives resize and teardown.
- Await operations sequentially from the test. Use `DispatchAsync` and
  `ReadAsync` for synchronous UI-owner work; don't drive the test renderer from
  a UI callback or call `RunAsync` on the already-running `Renderer`. A dispatch,
  input report or resize drains ready work without promising a new delivered frame.
- `RenderOnceAsync` requests a new scheduled native frame and waits for its
  delivery. It can coalesce with existing render demand. `CaptureAsync` just
  reads the last delivered copy; it does not paint, wait for future delivery or
  advance the clock. Resize dimensions and snapshot coordinates are terminal cells.
- `ManualTimeProvider` starts at timestamp zero and UTC Unix epoch, with .NET
  `TimeSpan` ticks (100 ns). It also works standalone. `Advance` jumps forward
  and runs timers due at that timestamp once, in registration order, on the
  calling thread. Periodic timers rearm from that timestamp; missed periods are
  coalesced. Advances must be nonnegative and leave UTC time representable.
  Call `Advance(TimeSpan.Zero)` to run already-due timers. Callback failures
  surface after the due batch runs: one failure is rethrown as-is, and multiple
  failures are combined in an `AggregateException`. Use
  `test.AdvanceAsync` for the hosted clock, so timer callbacks run on the UI
  owner and ready work drains afterward. Dispose application-owned timers yourself.
- Checked native retention verification is on by default (`SceneTestMode.Verify`).
  `Retained` uses ordinary retention; `FullFrame` forces full preparation/paint.
  For the verification contract, see the repository's `native/CONTEXT-HEADLESS.md`.

## Bounded waits

All helpers observe queued owner work and advance to relevant manual deadlines
without sleeps. By default they allow 20 deadline advances, with a separate
bounded allowance for ready owner turns or teardown. `maxPasses: 0` allows an
already-satisfied observation without advancing time. The driver also guards
owner waits with a real-time deadline (10 s); test predicates and callbacks must
return promptly. External I/O and future tasks posted by an outside producer
are not driven. For an animation alarm that is not yet due, step with `AdvanceAsync`.

| Helper | Completion |
| --- | --- |
| `FlushAsync` | No runnable/scheduled frame, pending input timer, owner work or output. An otherwise idle future animation alarm is allowed. |
| `WaitForVisualIdleAsync` | Quiescence or `quietFrames` consecutive new presentations with zero native cell updates (default 1). A changed frame resets the streak. |
| `WaitForAsync` | Read-only synchronous predicate succeeds on the UI owner. |
| `WaitForFrameAsync` | Synchronous predicate succeeds against a distinct delivered snapshot, evaluated off the owner. Returns that snapshot. |

Predicates are checked before advancing work. If the host is idle and no
predicate matches, or the bound is exhausted, the helper throws `TimeoutException`
with the scheduler state and last presented text. Run failures propagate.

## Keyboard and mouse

`Keyboard.PressKeyAsync` takes a case-insensitive name (`enter`/`return`,
`linefeed`, `tab`, `backspace`, `escape`, `space`, arrows `up`/`down`/`left`/`right`,
`home`/`end`, `insert`/`delete`, `pageup`/`pagedown`, `f1`–`f12`) or one Unicode
scalar. Pass flags from `KeyModifiers`. Legacy mode uses ordinary terminal
sequences and uses modifyOtherKeys for character combinations that need explicit
modifiers, such as Ctrl+H/I/J/M and their Alt variants.
`TestKeyboardMode.ModifyOtherKeys` prefers those explicit sequences for modified
character keys. `TestKeyboardMode.Kitty` supports the decoder's
additional function key names, distinct Alt and Meta, and `KeyEventKind.Repeat`
and `Release`; Kitty linefeed is Enter. Legacy Escape advances the manual clock
to resolve the parser's Escape ambiguity before the next report. `TypeTextAsync`
sends literal UTF-8 in every mode; `PasteAsync` sends one bracketed paste.
`SendInputAsync` accepts raw bytes for fragmented reports and parser-specific tests.
Input defaults to the production managed parser; the options also accept the
production Native and Shadow parser modes. The default production decoder limits
remain in effect (256 bytes per escape sequence, 1 MiB per paste).

`Mouse` exposes move, press, release, click, double-click, drag and four-direction
scroll. Coordinates are absolute, zero-based terminal cells. Reports go through
the production parser and hit routing against the last **presented** scene, so
present mutations before trying to click them. SGR mouse modifiers are Shift,
Alt and Control. Drag uses five interpolated motion reports by default (1–256
allowed). Clicks and drags do not advance time; use separate press/move/release
and `AdvanceAsync` to test held actions. `Position` and `PressedButtons` describe
reports sent by this helper; raw input or host mode changes can reset decoder state
independently.

## Snapshots and recordings

`FrameSnapshot` wraps an immutable `CellFrame`: row-major cells, dimensions, native
version, asset RID, width method, resolved text, continuation flags, packed colors
and full attributes. Columns are display cells, not UTF-16 offsets. Snapshot text
can omit display padding with `ToPlainText(trimTrailingSpaces: true)`. Use
`Serialize`/`Deserialize` for JSON fixtures and `expected.Diff(actual)` for metadata
and cell differences. Cells can hold context-local link IDs but do not own link
URLs. Image pixels and cursor state are outside the cell snapshot contract.

`FrameRecorder.Start()` subscribes to delivered frames and begins a fresh
recording; `Stop()` and `Dispose()` detach it. `Frames` returns a copied list of
full styled snapshots, zero-based recording numbers, host attempt IDs and
elapsed `TimeSpan` values from the manual clock. The recorder retains the latest
`capacity` frames (default 256) and counts older dropped frames. `Clear()` resets
the list and numbering without moving the start timestamp.

Behavior references: OpenTUI `d4a2af24ba50636da5f222367f91746a1bf89644`,
`packages/core/src/testing/{test-renderer,mock-keys,mock-mouse,manual-clock,test-recorder}.ts`
and `packages/web/src/content/docs/core-concepts/testing.mdx`. The .NET helpers
use the existing owner-thread driver, `TimeProvider` and `CellFrame`. See the
upstream MIT license in `notices/LICENSE` in the package.
