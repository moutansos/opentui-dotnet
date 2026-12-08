# QR Code source notices

The encoder, tables, and renderable behavior are adapted from `@opentui/qrcode`
in OpenTUI **0.8.4**, commit [`d4a2af24ba50636da5f222367f91746a1bf89644`](https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644).
Copyright (c) 2025 opentui. Distributed under the [upstream MIT license](LICENSE-OPENTUI.txt).

- [Encoder](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/lib/qrcode.ts),
  [byte encodings](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/lib/qrcode.encoding.ts),
  and [SVG/terminal helpers](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/lib/qrcode.render.ts).
- [Shift-JIS data](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/lib/qrcode.shift-jis.ts):
  all 6,944 entries are serialized as Unicode BMP code point and Shift-JIS code,
  in four-digit lowercase hex separated by a tab, sorted by Unicode code point.
  Source SHA-256 `7a5bf531931ab6b0e6954d63aab6639fea7e57d8aa931763b235dac4cd260a60`;
  embedded `ShiftJis.tsv` SHA-256 `bc2dc39a169bfdc24661993572265771aa1073d13c68fb0e55f0672193a57ea9`.
- [Renderable](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/renderables/QRCode.ts)
  and [demo](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/examples/src/qrcode-demo.ts).
- [Encoder conformance](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/lib/qrcode.conformance.test.ts)
  and [renderable tests](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/renderables/QRCode.test.ts).
  The repository's fixture generator executes the pinned encoder for its conformance inputs
  and additional parity samples. Matrices contain all modules packed row-major,
  most-significant bit first, with the final byte zero-padded.

From the .NET repository root, reproduce or check the fixtures, mapping, and
upstream license with Bun and a clean checkout of that exact OpenTUI revision:

```sh
bun Bbt.OpenTui.Tests/Fixtures/generate-qrcode-fixtures.ts /path/to/pinned/opentui --check
```

Remove `--check` to write the files. Bun is only needed to regenerate or compare
reference data. ZXing.Net 0.16.11 (Apache-2.0) is a repository test dependency
for independent decoding of captured cells; it is absent from the package.
