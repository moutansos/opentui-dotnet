# Windows console I/O verifier

This fixture runs without a desktop or Windows Terminal. It launches the real `CliRenderer` in ConPTY and uses a separate control pipe for assertions and handshakes. It also exercises `NativeSession` with standard output redirected to a named pipe.

## Server 2022 x64

With the Windows x64 asset restored from the lock and the usual pinned ABI tooling available, build on Linux x64 (the checked ABI generator is Linux x64):

```sh
dotnet build native/WindowsConsoleVerifier/WindowsConsoleVerifier.csproj -c Release -r win-x64 --self-contained false -o /tmp/opencode/win-console-verifier
```

Transfer the **entire** output directory to the Windows runner. With the x64 .NET 10 runtime installed, run the apphost as a standalone step with at least a two-minute timeout. The apphost starts the ConPTY child; do not invoke the DLL through `dotnet`:

```powershell
& .\win-console-verifier\WindowsConsoleVerifier.exe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
```

A pass ends with `Windows console I/O verification passed`. Keep the stdout and stderr of the step. The fixture reports the Windows build and process architecture. x64 execution does not qualify ARM64.

The fixture checks initial size and resize without a keystroke, modified keys and Unicode through the ConPTY input pipe, VT protocol records (paste, mouse, focus, OSC) through `WriteConsoleInputW`, and mode and code-page preservation across suspend, resume, and Ctrl+C. It detaches from the console in separate active and suspended child processes to check disconnect without relying on the OS killing the child. Console output includes scalars split across tickets' native spans and across the native chunk boundary. The redirected stdout cases check byte order, owner progress during backpressure, completion and cancellation for synchronous and overlapped pipes, including an overlapped handle already bound to an I/O completion port.

## Desktop checks

On an interactive Windows Terminal desktop, open the sandbox menu and an edit demo. Type and paste BMP and supplementary Unicode, use modified keys and mouse/drag, switch focus, and resize with no input. Run the sandbox with `--split-mode`, repeat resize, and exit with Ctrl+C. Confirm that the shell receives normal input and that echo, cursor, mouse, screen and code pages are restored. Run the Windows clipboard smoke there: a headless ConPTY supplies no desktop clipboard, and clipboard delivery uses the Win32 backend. Kitty file transport is unavailable in the pinned native Windows library.

The verifier injects terminal protocol records directly where the ConPTY host may translate or filter the wire sequence. Those cases do not verify Windows Terminal's key bindings, paste policy, mouse capture, font rendering, or desktop focus/clipboard. Hard window close and OS shutdown can terminate a process before it can repaint or restore a terminal; the detachment tests exercise handle loss while the process is still running. A Windows console scalar spanning native queue spans uses the pin's four-byte synchronous drain: the ABI allows one copied ticket and exposes no cross-span lookahead. That exceptional call can wait in `WriteConsoleW` if the terminal stalls. Regular Windows console output and redirected writes run on the copied-output worker.
