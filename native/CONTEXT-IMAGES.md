# Native images (#121)

`NativeImage` and `ImageRenderable` use OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked ABI 2.

```csharp
var view = new ImageRenderable(host.Context)
{
    Layout = new() { Width = 32, Height = 12 },
    Fit = ImageFit.Cover,
    Protocol = ImageProtocol.Auto,
};
using (NativeImage source = NativeImage.Decode(host.Context.ResourceContext, encodedBytes))
using (NativeImage thumbnail = source.Resize(width: 320))
    view.SetSource(thumbnail); // Native node owns its reference; both caller handles can go away.
host.Root.Add(view);
```

## Image resources

- `Inspect` reads native format and metadata without keeping a handle. `Decode` takes encoded PNG, JPEG, WebP or GIF bytes. GIF uses the first displayed frame; animated WebP is unsupported. Native may defer pixel validation for an opaque, orientation-free PNG until a pixel operation or block/Sixel draw. `Info` includes oriented dimensions, original dimensions, format, color status, orientation and alpha.
- `FromPixels` and `UpdatePixels` copy top-left RGBA8 or BGRA8 with straight or opaque alpha into packed straight-alpha sRGB RGBA8. Zero stride means `width * 4`; final-row padding is optional. Updates require exclusive raw-image storage and keep its dimensions. Keep the supplied managed memory stable until the call returns.
- `Resize` (area by default), `Extract`, `Extend`, `Transform` and `Composite` return independently disposable images. `Composite` uses native linear-light blending and clips negative offsets. `Clone` copies same-Context storage; `Retain` shares it. All resources and composites use an explicit `ResourceContext`. The checked native clone call needs both Contexts on the calling thread; .NET Contexts have distinct owner threads. For cross-Context use, transfer an owned pixel copy and create the new image on the destination.
- Use `CopyPixels`, `CopyPixelsTo` or `ToPng` for owned bytes. `TakePixels` transfers exclusive storage and consumes the image handle. The pin has no non-consuming borrowed pixel lease; to keep the source, use a copy or take pixels from a clone. `ImagePixelLease.Read` exposes a read-only span for a synchronous owner-thread callback. Context operations (including disposing the lease) are forbidden during that callback. Release the lease before closing the owner; it counts against native lease limits and blocks Context destruction. Native placements and retained handles can keep storage busy even after a node changes its source.
- Checked limits are 64 MiB of **encoded input**, 16,384 pixels per axis, 25,000,000 pixels (100,000,000 packed RGBA bytes), and 8,000,000 bytes for a decompressed ICC profile. Native allocation and handle/lease limits still apply.

## Scene and capture

`SetEncodedSource` decodes into the scene's Context; `SetSource` retains an existing same-Context image. A rejected replacement leaves the previous source bound. Pass `null` to `SetSource` to clear it. `RetainSource` gives the caller its own disposable handle. Unlike the TypeScript wrapper, the .NET API accepts bytes or a decoded image and leaves file/URL loading to the application.

`Fit` contains and centers, `Cover` fills and center-crops, and `Fill` stretches. `Crop` selects a top-left rectangle before fit, with `null` restoring the whole image. A positive crop that does not fit the current source shows the whole source, as specified by the checked ABI; the crop remains in effect for subsequent sources that fit. Use layout properties to size the node. Native scene layout, clipping, paint order and hit testing are unchanged by the wrapper.

`Auto` delegates protocol resolution to native (including configuration, capabilities and multiplexers). `Kitty`, `Sixel` and `Blocks` are explicit requests; Sixel needs terminal pixel geometry and falls back to blocks without it. Hosted terminal queries supply the geometry; custom Session drivers can call `SetTerminalImageResolution` with full terminal cell and pixel dimensions. The checked pin does not expose the effective protocol or fitted geometry of an individual placement. Native also imposes limits on mixed-protocol overlaps and large uploads.

`CellFrame` is the owned copy of the **prepared** native cells published at the presentation endpoint. `Cell.IsImage` reports the native image tag, independent of requested or effective protocol. `Text` is the native resolved glyph and may be a space: the pre-encoder buffer normally still has a placement when the encoder will materialize blocks. The checked ABI does not give the prepared snapshot the later encoded raster or block colors. No separate pixel, layout or terminal-display model is maintained. PNG bytes, placement IDs and upload completion are not part of capture. `FrameSnapshot` JSON round-trips the tag and treats older entries without `IsImage` as ordinary cells.

## Kitty transmission

`CliRendererOptions.KittyImageTransport` selects an initial mode; `CliRenderer.KittyImageTransport` changes it at runtime. A direct `NativeSession` exposes the same mode and copied status, and `SessionRendererOptions` configures the initial mode for that Session. Raw (the default) can reuse an encoded PNG. Zlib can fall back to inline raw/PNG; file transport requires a compatible local POSIX terminal and both a file query reply and an explicit upload reply. `KittyImageTransportStatus` reports the last actual encoding decision, file state, fallback reason, and pending files and bytes. Mode changes request a paced frame; reassigning the current mode does not restart negotiation. Hosted frames also continue while native reports unsent uploads, after the earlier frame's delivery fence.

Native creates and owns temporary files, using forwarded `TMPDIR` (or `/tmp`). Hosted input gives Kitty APCs to the checked file-reply handler before general capability handling. While probe or upload replies are outstanding, a recognizable Kitty reply prefix can outlast the ordinary Escape timeout, subject to the parser's byte limit. A custom driver can call `ProcessKittyImageReply` with a complete reply; `Retransmit` requests another frame. Delivery of output bytes does not acknowledge a file. Files survive a change to inline mode until acknowledgement or native expiry. While the Session is open and files remain, a `TimeProvider` alarm polls once per second on the same monotonic clock as the Session pump, even across pending frames and writer pressure. Native arms each five-second deadline at its first clock sample. Polling does not drain output. During close the checked poll is unavailable; the native close pump and destruction take over file cleanup. `CancelKittyImageTransport`, suspend, and Session teardown release native files; a Session with failed output still needs the existing transport-cancellation/teardown path. Native filesystem cleanup is best effort.

An incomplete graphics reply cannot absorb an ordinary control key (for example Ctrl+C), even if the file transfer ends before the key arrives. The native input adapter uses the checked reset for that partial APC, then passes the original key bytes to the native parser. Graphics-looking bytes inside bracketed paste and the two bytes of a fragmented ST retain their usual meaning.

## Verification

`NativeImageTests`, `ImageRenderableTests` and `KittyImageTransportTests` exercise production wrappers, native rendering, and the shared manual-clock host. FrameVerifier runs these cases under JIT, trimmed JIT, and NativeAOT. The tests observe decoded PNG and GIF fixtures, native block bytes, prepared placements, clipping and hits, paced deferred uploads, zlib retransmission, both probe ACKs, mismatched and matched upload ACKs, expiry under writer pressure, and teardown with files still pending.

```sh
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --demo image --interactive
dotnet build Bbt.OpenTui.Sandbox -c Release
python3 native/verify-images.py Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox
```

The PTY fixture also runs in `build.csx --test` and full CI. It captures the complete native Kitty upload before its placement packet and a native Sixel raster after a pixel-size reply, and verifies wire output and terminal restoration. It does not emulate an actual terminal's display.
