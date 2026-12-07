# Video fixtures

The MP4s are byte-for-byte copies of the [generated upstream fixtures] at OpenTUI
0.8.4 (`d4a2af24ba50636da5f222367f91746a1bf89644`). The upstream fixture README
records the FFmpeg commands. These clips contain generated patterns, solid color
and a sine wave; the upstream source is MIT.

| File | Use | SHA-256 |
| --- | --- | --- |
| `testsrc-160x90-24fps-2s.mp4` | Two seconds of H.264 test pattern with a stereo AAC tone; used in tests and the sandbox. | `eb9c78b1bd83adfeaa8f1c6d91399f1350e8b637bc20d5e745a617b01c3247f8` |
| `resolution-switch-160x90-to-6000x5000.mp4` | Valid opening metadata; later frame size exceeds the pinned decoder's image limit. | `93aa946239489d2c82041244e3ace5909ca8efd56bf7fb0d2bee8f6d076893b9` |

[generated upstream fixtures]: https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/tests/fixtures/video
