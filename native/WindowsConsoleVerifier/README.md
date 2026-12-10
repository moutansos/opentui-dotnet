# Windows console I/O verifier

This fixture runs without a desktop or Windows Terminal. It launches the real `CliRenderer` in ConPTY and uses a separate control pipe for assertions and handshakes. It also exercises `NativeSession` with standard output redirected to a named pipe.

## Server 2022 x64

With the Windows x64 asset restored from the lock and the usual pinned ABI tooling available, build on Linux x64 (the checked ABI generator is Linux x64):

```sh
dotnet build native/WindowsConsoleVerifier/WindowsConsoleVerifier.csproj -c Release -r win-x64 --self-contained false -o /tmp/opencode/win-console-verifier
```

Transfer the **entire** output directory to the Windows runner. With the x64 .NET 10 runtime installed, run the apphost as a standalone step with a five-minute timeout. The apphost starts the ConPTY child; do not invoke the DLL through `dotnet`:

```powershell
& .\win-console-verifier\WindowsConsoleVerifier.exe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
```

A pass ends with `Windows console I/O verification passed`. Keep the stdout and stderr of the step. The fixture reports the Windows build and process architecture. x64 execution does not qualify ARM64.

The fixture checks initial size and resize without a keystroke, modified keys and Unicode through the ConPTY input pipe, VT protocol records (paste, mouse, focus, OSC) through `WriteConsoleInputW`, and mode and code-page preservation across suspend, resume, and Ctrl+C. It detaches from the console in separate active and suspended child processes to check disconnect while the process is still running. Console output covers a copied read budget intersecting a scalar, a normal raw write and an ordinary renderer frame crossing the former native chunk boundary, ANSI and Win32 restoration after a rejected raw write, and closing the ConPTY output reader on invalid UTF-8. The redirected stdout cases check byte order, owner progress during backpressure, completion and cancellation for synchronous and overlapped pipes. The synchronous cancellation test observes pending kernel I/O while the blocked writer occupies the only pool worker. The overlapped case uses a handle already bound to an I/O completion port.

The embedded-terminal integration test uses this executable as a Windows fixture relay. Child input and resize cross ConPTY. The child paints in ConPTY and also emits its exact application byte stream on a separate pipe, so the driver can verify replies, modes, styling and reflow before conhost consumes queries and encodes screen updates. The Linux integration path still uses its Python PTY fixture. Both ConPTY fixture children open `CONIN$` and `CONOUT$` inside the attached child, even when the runner launches the verifier with redirected standard handles. The binding cases replace stdout after construction in both directions: a console host still writes and restores modes on the original ConPTY, and a redirected Session still sends raw bytes to the original pipe.

## Desktop checks

On an interactive Windows Terminal desktop, open the sandbox menu and an edit demo. Type and paste BMP and supplementary Unicode, use modified keys and mouse/drag, switch focus, and resize with no input. Run the sandbox with `--split-mode`, repeat resize, and exit with Ctrl+C. Confirm that the shell receives normal input and that echo, cursor, mouse, screen and code pages are restored. Run the Windows clipboard smoke there: a headless ConPTY supplies no desktop clipboard, and clipboard delivery uses the Win32 backend. Kitty file transport is unavailable in the pinned native Windows library.

The verifier injects terminal protocol records directly where the ConPTY host may translate or filter the wire sequence. Those cases do not verify Windows Terminal's key bindings, paste policy, mouse capture, font rendering, or desktop focus/clipboard. Hard window close and OS shutdown can terminate a process before it can repaint or restore a terminal; the detachment tests exercise handle loss while the process is still running.

Use `CliRenderer.CreateTerminal` to acquire and restore Win32 console modes. The low-level `Renderer.CreateTerminal` factory reports that it is unsupported on Windows; low-level sessions can still target stdout with caller-owned modes. Both capture the Windows stdout handle at construction: set the intended destination before constructing the host or Session, and keep that handle open through disposal. Replacing the process stdout slot later does not change the bound destination. Console output and redirected writes run on the copied-output worker. The pinned ABI exposes one live ticket and one front span. For Windows consoles the native queue admits one ordinary publication at a time, with the same maximum atomic byte count and a separate lifecycle reservation. Raw console writes must contain complete UTF-8 scalars; they are validated before native admission. Console tickets acknowledge only after the `WriteConsoleW` worker delivers their bytes; redirected handles preserve all bytes and keep their original queue capacity.
