# Checked audio (#123)

`Bbt.OpenTui.Audio.NativeAudioEngine` uses the nine `ot_audio_*` functions in OpenTUI **0.8.4** (`d4a2af24ba50636da5f222367f91746a1bf89644`), checked ABI 2. It can use a standalone `ResourceContext` or the same owner as a hosted scene (`host.Context.ResourceContext`). Creating an engine does not open a device.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Audio;

using ResourceContext owner = new();
using NativeAudioEngine audio = NativeAudioEngine.Create(owner);
AudioSound sound = audio.LoadSound(File.ReadAllBytes("cue.wav"));
audio.StartMixer();                   // Or Start() for the default playback device.
AudioVoice voice = audio.Play(sound, volume: 0.5f);
float[] samples = new float[256 * 2];  // 256 frames, stereo interleaved Float32 at 48 kHz.
audio.MixFrames(samples);
```

## Playback and ownership

- `LoadSound` decodes an entire WAV, MP3, or FLAC buffer synchronously. The caller may reuse the input after the call; the engine retains native sample storage until disposal. The checked ABI does not unload individual sounds or impose a separate decoded-memory budget. Use loaded sounds for short, reusable clips.
- `Play` starts one centered, non-looping voice per call, up to 32 active voices per engine. Sound and voice tokens retain and identify their engine, including when multiple engines share a Context; default tokens and tokens from other engines are rejected. `StopVoice` stops an active voice. A stopped or naturally ended voice reports `NativeHandleException` (`Stale`); treat tokens as short-lived. In the pinned [`audio.zig`][engine], the 26-bit generation can wrap after 67,108,863 uses of a single slot.
- Per-play gain and `SetMasterVolume` accept finite values from 0 through 4. Native owns the mix. `MixFrames` fills caller-owned mono or stereo memory, with silence while stopped and after voices end. This call advances active playback only in mixer mode; the device thread drives playback in device mode. Manual mixing and `StartMixer()` fail with `OT_INVALID_PHASE` while a device is open. `Stop()` releases the device and preserves sounds and voice cursors so you can resume or change modes.
- Invalid managed arguments throw argument exceptions. Native decode and device failures throw `NativeAudioException` with `Failure` and the copied `NativeErrorInfo`. The checked ABI only reports a single load/decoder failure status (it also covers native failures during decode allocation); there is no codec error detail. A full voice table reports `NativeException` with `OT_OBJECT_LIMIT`. There is no playback-completion event or device callback status channel. The native device callback can output silence if it cannot acquire the engine lock or if its mix fails.

Every wrapper call, including destruction and diagnostic error capture, runs on the Context owner via [the #85 dispatcher](CONTEXT-OWNERSHIP.md). The native playback device can have its own callback thread; it never calls managed code. Use the engine outside restricted Context callbacks and keep buffers stable (output buffers exclusive) until each synchronous call returns. Perform file and network I/O outside the Context owner. Dispose the engine to release sound storage and stop native playback, or close the owner to bulk-destroy its engines. The registration finalizer only queues release to the owner. Closing a borrowed Session alone does not dispose engines in a still-live Context.

## Pinned boundaries and differences from the TypeScript API

| Area | Checked ABI 2 at this pin |
| --- | --- |
| Lifecycle | Explicit start, stop, mixer-only start, and disposal. Fixed 48 kHz and default stereo device configuration. No device-start options, cached started queries, or lifecycle events. |
| Sounds and voices | Load bytes, play once, stop voice, master/per-play gain. No file convenience loader, unload, loops, pan, groups, or group gain. |
| Devices | `Start()` asks native for default playback. No enumeration, explicit selection, or forced miniaudio null-device selection. `StartMixer()` uses the real native engine with **no device**. |
| Streams | No checked create, write, end, restart, close, or stats. No native incremental playback, decoder-worker errors, underrun counters, buffering state, or reconnect wrapper. A loaded sound's clean end or a stopped mix is silence, not a streaming underrun. |
| Capture and taps | No checked enumeration/selection, capture start/stop/read/stats, recorder, engine stats, or playback tap. Manual mixer output is available directly in no-device mode. |

The npm binary also exports older `audio*` functions, used by [the pinned `audio.ts`][ts] and [its `zig.ts` bridge][zig]. Those functions are outside [`opentui.h`][header]. [`audio-abi.zig`][legacy] uses the first audio engine in a Context rather than a checked engine identity. This binding uses only [`context-audio-abi.zig`][checked] via its generated ABI. It does not fill the missing operations with legacy imports, miniaudio imports, or managed stand-ins. The TypeScript docs for [playback][playback], [streaming][streaming], and [capture][capture] describe that broader legacy surface.

## Managed ICY stream ingestion

`IAudioStreamDemuxer<TMetadata>` is independent of the native engine. `IcyStreamDemuxer` ports the pinned [framing][icy-demux], [header selection][selector], and [field parsing][icy-fields]: it splits incoming bytes at `icy-metaint`, removes ICY metadata, and emits audio slices and changed metadata in arrival order. Missing ICY headers yield no parser; ICY headers without a positive interval yield a headers-only parser. Interval validation trims ECMAScript whitespace and line terminators, matching the pinned header parser. An invalid or ambiguous interval and EOF during a metadata block (including a missing length byte) produce `InvalidDataException`. Clean EOF partway through an audio interval is valid. Zero blocks, unparseable blocks and equivalent updates produce no metadata change.

Use one parser per connection and call it serially. `Push` consumes each chunk eagerly; finish using its borrowed audio slices before reusing the chunk. `InitialMetadata` and emitted snapshots own immutable header and field dictionaries. The parser uses Windows-1252 by default; pass a .NET `Encoding` to override it. UTF-8 and either byte order of UTF-16 consume one matching leading BOM per metadata block. Header names are lowercased; field names remain case-sensitive. `Flush` is for clean EOF; a custom demuxer can release its own resources via `Abort` on interruption. Applications own the source, HTTP request policy, retries, and consumption of outputs; the parser has no transport or decoder.

## Examples and verification

```sh
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --audio-playback
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --audio-playback --no-device
dotnet build Bbt.OpenTui.Sandbox -c Release
Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox --audio-stream 'https://example.org/radio' > radio.mp3
python3 native/verify-audio.py Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox
dotnet run --project native/FrameVerifier -c Release -- Audio/ --report
```

Replace the example URL with an HTTP(S) stream and choose a filename matching its codec. Redirect stdout to a file or pipe; the example refuses terminal stdout before making a request. It requests ICY metadata and validates every original `Content-Encoding` value before reading the body. It accepts `identity` and at most one gzip, deflate, or Brotli layer, which it decompresses before demuxing. Encoded audio goes to stdout and station/title to stderr; Ctrl+C cancels the HTTP read. The example does not play the stream. The no-device playback example prints the peak measured from the native mix. The sandbox verifier uses loopback HTTP and a PTY to check these boundaries in `build.csx --test` and full CI.

`FrameVerifier` source-links the production wrappers and these tests. The playback cases use the shared headless driver and the real native no-device engine: they verify nonzero stereo and mono PCM, per-voice and master gains, stopped silence and resume without advancing the cursor, decoder failure, voice exhaustion and expiry, and independent engine/Context teardown. The ICY cases exercise production framing over arbitrary boundaries, metadata snapshots, interval validation, and typed truncation. Neither suite requires audio hardware or an internet station.

[header]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/include/opentui.h
[checked]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/context-audio-abi.zig
[legacy]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/audio-abi.zig
[engine]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/audio.zig
[ts]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/audio.ts
[zig]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/zig.ts
[playback]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/core-concepts/audio.mdx
[streaming]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/application-apis/audio-streaming.mdx
[capture]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/application-apis/audio-capture.mdx
[selector]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/audio-stream/demuxer.ts
[icy-demux]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/audio-stream/icy/demuxer.ts
[icy-fields]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/audio-stream/icy/metadata.ts
