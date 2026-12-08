# Bbt.OpenTui.QrCode

Optional .NET 10 package for QR Code Model 2 matrices and a native-scene `QRCodeRenderable`.
Install it separately; the package depends on the exact matching `Bbt.OpenTui` version.
The encoder is managed and can run without creating a Context. The renderable uses the
same checked OpenTUI 0.8.4 library as core (packaged for linux-x64/glibc).

```sh
dotnet add package Bbt.OpenTui.QrCode --version 0.2.0
```

## Render a symbol

<!-- package-verifier-sample -->
```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.QrCode;
using Bbt.OpenTui.Renderables;

using RenderContext scene = new(40, 20);
using QRCodeRenderable qr = new(scene, "日本語")
{
    QuietZone = 4,
    EncodeOptions = new() { Kanji = true },
    ForegroundColor = Color.Black,
    BackgroundColor = Color.White,
    FallbackContent = "Resize for QR",
};
scene.Root.Add(qr);
var frame = await scene.Render().Presentation ?? throw new InvalidOperationException("No frame presented.");
if (qr.Bounds != new CellRect(0, 0, 29, 15) || qr.Symbol.ContainsEci ||
    frame[0, 0].Background != Color.White || frame[4, 2].Text != "█")
    throw new InvalidOperationException("Unexpected QR size or cells.");
Console.WriteLine("OK");
```

Use `new QRCodeRenderable(host.Context, content)` and `host.Root.Add(qr)` for an
existing `CliRenderer`. `Content`, `ErrorCorrectionLevel` and `EncodeOptions` rebuild
the symbol; a failed replacement preserves the prior symbol and settings. The
immutable `Symbol` exposes the selected version, level, mask and modules. Use the
normal tree lifecycle (`Remove` detaches, `Dispose` retires) and owner-dispatched
mutations for hosted UI updates.

- **Sizing:** `QuietZone` defaults to four light modules and cannot be smaller. An
  integer `Scale` defaults to 1 and represents the number of columns per module;
  two vertical module pixels share each terminal cell (`▀`, `▄`, or `█`). For `n`
  total modules including the quiet zone at effective scale `s`, the intrinsic size
  is `n*s` columns by `ceil(n*s/2)` rows. Native Yoga lays out the measured leaf;
  the default self-alignment is `FlexStart` to keep the natural width. Set `Layout`
  to override alignment or provide an explicit box.
- **Fitting:** `Contain` chooses the largest positive integer scale up to `Scale`
  that fits. It centers the symbol in an oversized box, or paints the optional
  `FallbackContent` using `FallbackColor` when scale 1 cannot fit. `None` uses the
  configured scale, cropped to the accepted box and native clip. For scanning use
  `Contain` and keep the entire light border visible.
- **Paint:** `ForegroundColor` (black by default) is the dark ink;
  `BackgroundColor` (white) also fills the quiet zone. The native scene orders and
  clips the recorded drawing, applies opacity and determines hit targets. The leaf
  has no child renderables. It caches the encoded matrix and records the visible
  glyph runs when native requests paint, without the upstream private framebuffer
  cache. Run batching keeps a large scaled code from issuing a command per cell.

## Encode without a scene

```csharp
using Bbt.OpenTui.QrCode;

QRCode qr = QRCode.EncodeText("OpenTUI 日本語", ErrorCorrectionLevel.Q,
    new() { Kanji = true, BoostErrorCorrection = false });
bool[][] modules = qr.ToMatrix();  // Independent row-major copy, true is dark.
Console.WriteLine($"Version {qr.Version}, size {qr.Size}, mask {qr.Mask}");
string svg = qr.ToSvgString(moduleSize: 8);
string ansi = qr.ToTerminalString(ansi: true);
```

| Option | Default | Behavior |
| --- | --- | --- |
| `MinVersion` / `MaxVersion` | `1` / `40` | Choose the first version in the inclusive range that fits. |
| `Mask` | `null` | Try masks 0–7 and choose the lowest penalty, or force one. |
| `BoostErrorCorrection` | `true` | Raise the requested level (`L`, `M`, `Q`, `H`) when it fits at the selected version. The default requested level is `M`. |
| `Optimize` | `true` | Use mixed numeric, alphanumeric, byte and opt-in Kanji segments; when disabled, use one whole-input data mode. |
| `Kanji` | `false` | Allow the QR Kanji mode for two-byte values in the pinned Shift-JIS table and QR ranges. |
| `ByteEncoding` | `Utf8` | Use UTF-8, ISO-8859-1 or the exact upstream Shift-JIS lookup when text needs byte mode. |
| `EciForUtf8` | `true` | Infer ECI 26 for UTF-8 byte segments. Shift-JIS infers 20 and ISO-8859-1 has no inferred ECI. |
| `EciAssignment` | inferred | Override with an assignment from 0 to 999999 or set `null` to suppress it. Applies to generated text byte segments. |
| `Fnc1First` / `Fnc1Second` | `false` / `null` | Add GS1/FNC1 signaling. A second-position indicator is two digits or one ASCII letter. |
| `StructuredAppend` | `null` | Add a header with one-based position, total (2–16), and shared parity byte. |

`EncodeBytes` takes raw bytes without automatic ECI. Use `EncodeSegments` with
`QrSegment` factories for explicit numeric, alphanumeric, byte, Kanji or control
segments. Byte factories accept `ReadOnlySpan<byte>` or encoded text; use
`MakeKanjiFromShiftJis` for explicit Shift-JIS pairs. `EncodeTextBytes` exposes the
three text encodings and rejects unrepresentable input for Latin-1 and Shift-JIS.
For ECI switches in text, `EncodeEciText` recognizes `\` followed by six ASCII digits
and treats `\\` as a literal backslash. Custom ECIs require already encoded bytes
if their conversion isn't one of the built-in encodings. `EncodeGs1Text` accepts a
prepared payload or typed `Gs1Element` values; it doubles data percent signs and
inserts requested separators between elements. `EncodeStructuredAppend` accepts
2–16 arrays of segments and computes their shared XOR parity from source bytes.

## Parity and limits

The encoder matches the pinned Model 2 behavior, including tie-breaking, capacity,
automatic correction boosting, format/version placement and Reed–Solomon block
interleaving. The TSV is the pinned upstream Shift-JIS map, including its aliases;
the runtime neither loads system code pages nor registers an encoding provider.

The typed .NET API uses `null` for the automatic mask, byte spans for binary
input, and a nullable bit count for segments whose character count does not fit a
version. `ToSvgString` rejects non-finite geometry. For the upstream text-to-SVG
shortcut, use `QRCode.EncodeText(...).ToSvgString(moduleSize: 8)`. The ECI escape
helper exposes an initial byte encoding and omits upstream's unused `defaultEci`
argument. `EncodeGs1Text` retains the pin's segmentation using `MinVersion`.
Data outside the requested version/level capacity throws. The renderable accepts
integer quiet zone/scale and printable ASCII fallback text; the pin indexed its
fallback by UTF-16 code unit. Its color properties take `Color` values; assign a
default color explicitly to reset it. React/Solid adapters and Model 1/rMQR are outside
this package. The package has no decoder. Physical scan reliability depends on
terminal cell proportions, font, contrast and the scanner.

See [source and license notices](NOTICE.md) for exact provenance. Tests compare
complete row-major matrices generated by the pin across every version, all
levels/masks and all payload modes; they also reconstruct pixel rasters from
captured native cells and decode them with the test-only ZXing.Net reader.
