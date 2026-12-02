# Bbt.OpenTui.TreeSitter

Optional syntax highlighting for Bbt.OpenTui on **Linux x64 with glibc**. Install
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
it by a unique path, then removes the copy. The temporary filesystem must allow
native library loading. Sibling dependencies resolved through `$ORIGIN` are
unsupported; compile a standalone grammar. Query files are limited to 1 MiB
each and are verified before use.

## Building and packing from the checkout

The optional package contains source pins and license notices in `native/`.
`python3 native/tree-sitter/build.py` prepares the native asset for local builds
and can reuse an existing output; `--rebuild` forces a fresh build. For releases,
run `dotnet script --disable-isolated-load-context build.csx -- --pack` (or
`--ci`). Both rebuild from SHA-256-locked source archives before building or
testing. The pack target compares the cached ELF and sidecar against a second
clean native build, then stages the clean ELF and checksum in a private pack
directory. Normal `dotnet pack` compiles against that checksum; `--no-build`
requires an already matching DLL. Both verify the checksum embedded in the
exact DLL selected by NuGet and archive a private copy of that DLL with the
staged ELF. Direct `dotnet pack` requires the prepared asset and source cache. Use
`--offline` on `build.csx` to require cached, valid archives. A matching ELF and
checksum sidecar alone cannot stand in for those archives.
