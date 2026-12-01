# Checked clipboard service — #107

`ResourceContext.Clipboard` is the process-host service. `NativeSession.Clipboard`
and `CliRenderer.Clipboard` use that same host service and add the exact Session's
terminal path. Constructing a Session, selecting text and dispatching a bracketed
paste do not read or write the clipboard.

```csharp
ClipboardService clipboard = host.Clipboard;
ClipboardMutationResult copied = await clipboard.WriteTextAsync(text,
    ClipboardDestination.BestAvailable, cancellationToken: cancellationToken);

ClipboardHostResult paste = await clipboard.ReadAsync(["text/plain"],
    cancellationToken: cancellationToken);
if (paste.Representation is { } content)
{
    string textToInsert = Encoding.UTF8.GetString(content.Data.Span);
    await host.InvokeAsync(() =>
    {
        if (editor.Focused) editor.InsertText(textToInsert);
    });
}
```

The sandbox `text-selection` demo snapshots `GetSelection().SelectedText` on the
UI thread for **Alt+C**, and explicitly inserts host text into the focused textarea
for **Alt+V**. A read returns data without raising `Paste` or targeting an editor.
Do not synchronously wait for a clipboard task on the Context owner. Native
callbacks may not start clipboard work. The Session-bound service requires an
open, attached Session outside managed frame preparation.

## Routing and outcomes

Write and clear require a destination and support both clipboard (default) and primary:

| Policy | Local Session | Remote Session |
| --- | --- | --- |
| `TerminalOnly` | OSC 52 | OSC 52 |
| `HostOnly` | Process host | Process host with `allowRemoteHost: true` |
| `BestAvailable` | Process host; try OSC 52 if unsupported or failed | OSC 52 |
| `All` | Both | OSC 52, plus process host with `allowRemoteHost: true` |

Remote is the checked Session's live flag. Without a Session, host access is local
and an explicitly requested terminal destination reports `Unsupported`. `All`
reports each outcome, including partial success. A pre-cancelled mutation skips both
destinations; later cancellation cannot undo terminal admission. Timeout, cancellation
and limits do not trigger fallback. Invalid arguments or a closed Context/Session
reject the call.

`ot_session_clipboard` writes or clears only. On **0.8.4 `d4a2af24`, checked ABI 2**,
the terminal must be active and `ot_session_capabilities.osc52_support` must be `1`.
The pin sets this on a positive XTGETTCAP `Ms` reply. Missing or negative replies
leave it unknown; the native heuristic OSC 52 flag is not a positive reply. The
wrapper emits no clipboard bytes for unknown support, unlike the pin's optimistic
TypeScript adapter. The native encoder owns base64, target letters, clear framing
and tmux/screen wrapping. OSC 52 uses ordinary, atomic output behind earlier bytes.
Rejection does not retry or consume restoration capacity. `Accepted` means queued
locally; delivery and clipboard policy remain under the transport and terminal.
An explicitly initialized MemoryOutput Session uses its transcript. Uninitialized
or suspended Sessions emit no clipboard bytes.

## Host data, backends and lifetime

`ReadAsync` always reads the process host, including when called through an SSH
Session. There is no checked remote read or OSC 52 clipboard query. Supply 1–64
preferred MIME essences of up to 255 ASCII bytes each, without parameters. They
are normalized to lowercase. Reads return the matching MIME and owned bytes,
including image data where offered. `Failed` can include a copied native clipboard
error code and diagnostic; those codes are separate from `ot_status`. An unsupported
backend may log loading or connection causes through the pin's process logger
without attaching an operation diagnostic.

`ResourceContextOptions.Clipboard` defaults to 8 MiB each for read and UTF-8
write, 64 Mi pixels, 512 MiB conversion bytes, 16 concurrent operations and
provider transfers (each configurable up to 64), and a cooperative 1,000 ms
native deadline. For an admitted, validated host operation, zero returns `TimedOut`
after the cancellation check without creating the host service or consuming a slot.
Writes reject empty text, NUL and invalid Unicode; use `ClearAsync` to clear.
Native copies the start request. The owner copies the result before destroying the operation; bytes survive
Context shutdown. Limits are per operation; raw encoded images are byte-limited,
and conversion limits apply on backends that transcode.

- The locked package supplies Linux x64/glibc. The pin tries Wayland
  (`libwayland-client.so.0`, `WAYLAND_DISPLAY` or `WAYLAND_SOCKET`) before X11
  (`libxcb.so.1`, `DISPLAY`) when Wayland reports unsupported. Ordinary Wayland
  access needs a compositor data-control protocol; primary support is separate.
  `WaylandSeat` overrides native seat selection. A `WAYLAND_SOCKET`-only
  inherited descriptor is one-shot; use one host service in that process.
  WSL disables host clear and primary. WSLg has special read/fallback and
  BMP-to-PNG paths. Linux reads text and offered PNG, JPEG, WebP and GIF. The
  checked pin writes text only. Upstream's Win32 and macOS backends are outside
  the package's supported asset RID.
- On Linux the Context may remain the selection provider after write completion.
  The owner continues bounded provider turns while native reports work. Keep the
  Context alive while offering data. Closing a borrowed Session leaves the Context
  service running. Clear does not erase a clipboard manager's history.
- Cancellation runs on the owner. On X11, `Cancelled` or `TimedOut` after a
  mutation is dispatched can mean the pin abandoned confirmation; the write or
  clear may still take effect. The X11 connection handshake is shared and can
  remain in flight after caller cancellation.
- On Wayland, `Cleared` reports that the native client queued or flushed the
  request. The pin requests a compositor round trip in the background; it does
  not wait for that confirmation before returning `Cleared`. Immediate Context
  shutdown can disconnect before the compositor processes the clear.
- Context shutdown cancels remaining operations, releases providers and destroys
  the service only after retirement
  of its workers, independently of Session output and storage leases. Synchronous
  Context disposal can report busy; timing out or cancelling `CloseAsync` cancels
  the wait while worker retirement continues. Finalizers only post owner work.

## Verification

`native/SessionVerifier/verify.py` runs no-display, policy, limits, cancellation
and exact stdout PTY checks under JIT, trimmed JIT and NativeAOT. With libxcb, it
also holds a real X11 setup handshake open on a loopback socket, checks the pending
operation and native thread, and confirms task, thread and connection settlement
after Context close. To round trip on a disposable running X11 or Wayland display,
run `python3 native/SessionVerifier/verify-clipboard.py <SessionVerifier> --backend x11|wayland`.
This replaces and clears the display's clipboard and primary selections. The
`--clipboard image <path>` check expects an independent provider already serving
that PNG. `ClipboardTests` exercises the production headless driver for memory,
capability, lifecycle and output-pressure behavior.
