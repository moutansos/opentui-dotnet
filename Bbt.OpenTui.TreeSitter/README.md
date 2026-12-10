# Bbt.OpenTui.TreeSitter

Optional syntax highlighting for Bbt.OpenTui on Linux and Windows x64. Install
`Bbt.OpenTui.TreeSitter` to opt in. It uses Tree-sitter C 0.25.10 with six bundled
grammars and queries from OpenTUI 0.8.4. There is no JavaScript runtime or asset
download in an application. `Bbt.OpenTui` itself has no Tree-sitter dependency.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.TreeSitter;

using ResourceContext owner = new();
await using TreeSitterClient client = new(owner);

TreeSitterHighlight result = await client.HighlightAsync(
    "const message: string = \"Hello\";", "example.ts", snapshot =>
    {
        // This synchronous callback runs on the Context owner.
        // Apply the snapshot to an OpenTUI document or update application state here.
        foreach (TreeSitterCapture capture in snapshot.Captures)
            Console.WriteLine($"{capture.Group}: {snapshot.Text[capture.Start..capture.End]}");
    });
```

## Documents and ownership

- Assign the client to `CodeRenderable.Highlighter` for asynchronous syntax-highlighted
  display in a native text view. See the [renderable example and hook contract](../Bbt.OpenTui/Renderables/README.md#syntax-highlighted-code).
- `HighlightAsync` parses once. `UpdateDocumentAsync` takes a complete text
  snapshot and a strictly increasing version for the given document ID. It
  computes one contiguous splice and reparses with the preceding edited tree if
  its grammar still matches. It queries the whole new tree and reparses injected
  regions, so the result is complete regardless of where the edit happened.
  `CloseDocumentAsync` releases the cached tree and version.
- Captures carry half-open UTF-16 offsets into `Text`, with overlapping,
  duplicate, and zero-width captures preserved. They can include injection and
  conceal metadata. Convert these source offsets before applying styles to a
  native buffer API that expects display columns. An unregistered type produces
  `HasParser == false` and no captures. Asset/query failures fault the task.
- A client serializes native parsing and querying off the owner. Snapshots are
  delivered in that order; the task completes after its optional synchronous
  callback. Callbacks may start further work or request disposal; await new work
  asynchronously outside the callback. Compare `Version` with application state
  before displaying a result. Using `await` does not imply owner-thread affinity.
- Cancellation is cooperative during parsing and querying. An operation that
  commits its parse before cancellation may retain that version even if delivery
  is canceled. Cancellation cannot interrupt an executing owner callback. Dispose
  the client before its Context; it can also take a lifetime cancellation token.
  Disposal joins parser cleanup, suppressing callbacks that have not entered the
  owner. If the Context rejects publication during shutdown, the client closes.

## Grammars and trusted assets

Bundled types are `javascript` (with `javascriptreact` alias), `typescript`,
`typescriptreact` (TSX), `markdown`, `markdown_inline`, and `zig`. Markdown
highlights inline content and fenced code when the embedded type is registered.
`TreeSitterFileTypes` detects language names from extensions, paths and fence info
strings. `ResolveFileTypeAsync` also considers this client's registered names,
and returns a canonical name only if it has a grammar.

`RegisterParserAsync` takes a `TreeSitterParser` with the path and symbol of a
native grammar (`tree_sitter_<language>`), plus a UTF-8 highlight query and
optionally an injection query. Supply each `TreeSitterAsset` as an absolute path,
expected SHA-256 and provenance (for example a source repository and commit).
The grammar must use Tree-sitter language ABI 13–15. Register aliases, basenames,
extensions and injection mappings on the descriptor; replacing a canonical
registration verifies the new assets before releasing its old trees and grammar.
Canonical names and aliases share a namespace. A different registration cannot
claim either, even with different casing or surrounding whitespace.

Put externally obtained assets in an application-managed, versioned trusted
directory, for example `$XDG_DATA_HOME/<app>/tree-sitter/<language>/<version>/`
or `~/.local/share/<app>/tree-sitter/<language>/<version>/` on Linux. There is no
search or cache population in these directories. Do not accept grammar paths or
hashes from the document being highlighted. A native grammar is executable code;
trust its publisher, transitive native dependencies and directory permissions.
The client verifies a private copy in the system temporary directory and loads
it by a unique path. Linux unlinks the copy after loading; Windows removes it
after releasing the grammar's DLL if no other handle keeps it open. The temporary
filesystem must allow native library loading. Compile a standalone grammar
(`.so` on Linux, `.dll` on Windows); sibling dependencies at the original asset
path are unsupported.
Query files are limited to 1 MiB each and are verified before use.

## Building and packing from the checkout

Build and pack the checkout on glibc Linux x64, including when targeting Windows.
The shared OpenTUI ABI check uses a pinned Linux `libclang.so`. Run the
resulting `win-x64` test outputs and consume the resulting packages on Windows.

To build the mixed Linux x64 and Windows x64 package on Linux, install Zig
0.15.2 on `PATH` or set `TREE_SITTER_CC_WIN_X64` to the Linux Zig executable:

```sh
dotnet tool restore
export TreeSitterRids='linux-x64;win-x64'
dotnet script --disable-isolated-load-context build.csx -- --pack
```

Use the same `TreeSitterRids` for `--build`, `--test`, and `--ci` when building or
verifying this package configuration. Include the Linux host RID in selections
used by `--pack` or `--ci` so the Linux package consumer has a matching library.
Use `--offline` to require cached native source archives and ABI toolchain;
NuGet restore is separate.

For direct `dotnet pack Bbt.OpenTui.TreeSitter -c Release` on Linux, first
run the `--build --all-rids` step below. When preparing Tree-sitter separately,
repeat `--rid` for the selected RIDs (for example,
`python3 native/tree-sitter/build.py --rid linux-x64 --rid win-x64`) and keep
`TreeSitterRids` set to that same list for both build and pack. The standalone
native script defaults to `linux-x64` on Linux; `--rebuild` bypasses its cache.

For Linux RIDs the script prefers `TREE_SITTER_CC_<RID>` (uppercase, underscores
for hyphens), then `TREE_SITTER_CC`, `CC`, or `cc`. A cross compiler wrapper can
select a target sysroot and a linker that accepts the GNU ELF linker flags in
the build. The build checks the resulting ELF machine and libc with `readelf`.
For `win-x64`, it checks the PE machine, exports, and system-only imports.

The package contains the source pins and license notices in `native/` and one
library per selected RID, such as `runtimes/linux-x64/native/libbbt-opentui-tree-sitter.so`
and `runtimes/win-x64/native/bbt-opentui-tree-sitter.dll`. The pack target
rebuilds and checks each library independently against the prepared bytes and
checksum, then stages the clean set privately using cached source archives.
Normal `dotnet pack` embeds those RID-specific checksums in the assembly;
`--no-build` requires a DLL with the exact same RID set and checksums. Both modes
archive a verified private copy of NuGet's selected DLL with the clean native libraries.

### Running the Windows tests

On Linux, keep `TreeSitterRids='linux-x64;win-x64'` and run:

```sh
dotnet script --disable-isolated-load-context build.csx -- --build --all-rids
dotnet build Bbt.OpenTui.Tests -c Release -r win-x64 --no-self-contained -o .build_output/windows-tests
```

Copy the entire output directory to Windows x64, including `runtimes/`. With
the .NET 10 SDK installed, run `dotnet vstest .\Bbt.OpenTui.Tests.dll` from that
directory. For the local grammar fixtures, put Windows Zig 0.15.2 on `PATH` or
set `TREE_SITTER_CC_WIN_X64` to the Windows `zig.exe`.
