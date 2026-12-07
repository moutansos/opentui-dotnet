# Bbt.OpenTui.Fonts.CFonts

An optional companion to `Bbt.OpenTui` that provides the seven bitmap faces
from OpenTUI 0.8.4: Tiny, Block, Shade, Slick, Huge, Grid and Pallet.

```sh
dotnet add package Bbt.OpenTui.Fonts.CFonts --version 0.2.0
```

The package depends on the exact matching version of `Bbt.OpenTui`. Pass a face
explicitly to `ASCIIFontRenderable`, `ASCIIFont.MeasureText`, `ASCIIFont.Draw`,
or `SelectRenderable<T>.Font`. Select uses native text when `Font` is `null`.
For example, given an existing `RenderContext`:

```csharp
using Bbt.OpenTui.Fonts;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

var banner = new ASCIIFontRenderable(context, CFonts.Block) { Text = "OPEN" };
context.Root.Add(banner);

var size = ASCIIFont.MeasureText("OPEN", CFonts.Block);
```

Faces are immutable and may be shared. They are read from assembly resources,
including in trimmed and NativeAOT applications. Applications with their own
font data can create an `ASCIIFontFace` using only `Bbt.OpenTui`.

## Licenses

The managed companion code is MIT. The cfonts bitmap data is GPL-3.0-or-later.

Copyright (c) Dominik Wilkowski.

The package includes the original, editable JSON, the GPL license text, and
the [upstream notice](Fonts/NOTICE.md) under `Fonts/`.
