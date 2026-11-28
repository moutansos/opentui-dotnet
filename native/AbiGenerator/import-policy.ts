// One-time review aid, NOT a build/generation step. The emitted explicit JSON is
// reviewed and committed. C# pointer types never use TS's buffer/ptr distinction.
import { createHash } from "node:crypto"
import { resolve } from "node:path"

const root = resolve(process.argv[2] ?? (() => { throw Error("Pass the exact upstream source directory") })())
const source = `${root}/packages/core/scripts/native-abi-pointers.ts`
const { nativePointerPolicies, nativeAddressFields } = await import(source)
const pointers: Record<string, object> = {}
for (const [name, positions] of Object.entries(nativePointerPolicies)) {
  for (const [index, value] of Object.entries(positions)) {
    const callback = value.source === "callback"
    pointers[`${name}:${index}`] = {
      nullable: value.nullable === "empty" ? "zero-count" : value.nullable === "optional" ? "always" : "never",
      lifetime: value.retention.includes("measure") ? "measure" : value.retention.includes("observer") ? "observer" : name === "ot_session_drain_output" && index === "5" ? "drain" : "call",
      ownership: callback ? "borrowed callback; caller retains code/state until cleared or owning resource destroyed; never unwind" : "borrowed storage for this call; input handles never transfer ownership and copying handles never retains resources; successful create/acquire outputs grant the header's release obligation; failure grants no ownership",
      ...(value.nullable === "empty" ? { condition: "NULL only when corresponding header span length/capacity is zero" } : {}),
      ...(value.result ? { result: "On success owns Context; destroy on creating OS thread with ot_context_destroy. On every failure *out_context is NULL (when output pointer is non-NULL); no ownership transfer." } : {}),
    }
  }
}
// Upstream TS is deliberately more restrictive than C for its buffer views. The
// native writer is borrowed for this drain only; user_data is always nullable.
pointers["ot_output_write_callback:1"] = { nullable: "zero-count", condition: "byte_count == 0", lifetime: "call", ownership: "native byte span, borrowed only during callback; copy before returning; never unwind; return -1 on failure" }
pointers["ot_scene_measure_callback:7"] = { nullable: "never", lifetime: "call", ownership: "write exactly two finite nonnegative floats before returning, including on managed failure; capture exception and report after return" }
pointers["ot_session_drain_output:5"] = { nullable: "never", lifetime: "drain", ownership: "borrowed for this synchronous drain only; no callback/user_data retained; return delivered prefix, zero for backpressure or -1 for failure; never unwind or reenter mutations" }
// Native C span rules, rather than inheriting TS's non-null view convention.
for (const [key, count] of Object.entries({
  "ot_buffer_draw:5": 6, "ot_buffer_draw:7": 8,
  "ot_buffer_draw_grid:4": 5, "ot_buffer_draw_grid:6": 7,
  "ot_buffer_draw_grayscale:3": 4,
  "ot_text_buffer_replace_styled_batch:1": 2, "ot_text_buffer_replace_styled_batch:3": 4,
  "ot_text_buffer_replace_styled_batch:5": 6, "ot_text_buffer_replace_styled_batch:7": 8,
  "ot_text_buffer_replace_styled_batch:9": 2,
  "ot_session_clipboard:3": 4, "ot_session_notification:2": 3,
  "ot_session_set_screen:5": 6,
})) pointers[key] = { ...pointers[key], nullable: "zero-count", condition: `parameter ${count} == 0`, countParameter: count }
pointers["ot_session_attach_renderer_with_env:3"] = { ...pointers["ot_session_attach_renderer_with_env:3"], nullable: "zero-count", condition: "options.entry_count == 0 and options.byte_count == 0" }
for (const key of ["ot_buffer_create:2", "ot_edit_buffer_create:2", "ot_session_create:2", "ot_buffer_acquire_lease:2", "ot_scene_frame_acquire_buffer_lease:4", "ot_edit_buffer_get_info:2", "ot_scene_get_layout:3"])
  pointers[key] = { ...pointers[key], outputOnFailure: "unchanged; no ownership transfer or lease acquired" }
pointers["ot_session_drain_output:3"] = { ...pointers["ot_session_drain_output:3"], outputOnFailure: "unchanged; writer -1 stops transport with OT_OUTPUT_FAILED and bytes are never replayed" }
const addresses: Record<string, object> = {}
for (const [record, fields] of Object.entries(nativeAddressFields))
  for (const [field, value] of Object.entries(fields)) addresses[`${record}.${field}`] = value

// Reviewed families: selectors are NOT flags; limits, unrelated prefixes,
// sentinels and protocol byte counts do not get swept into enums.
const families: Record<string, [boolean, string[]]> = {
  NativeStatus: [false, ["OT_OK", "OT_INVALID_ARGUMENT", "OT_UNSUPPORTED_VERSION", "OT_OUT_OF_MEMORY", "OT_WRONG_THREAD", "OT_INTERNAL_ERROR", "OT_CONTEXT_BUSY", "OT_WRONG_CONTEXT", "OT_WRONG_KIND", "OT_STALE_HANDLE", "OT_WRONG_SESSION", "OT_OUTPUT_BACKPRESSURE", "OT_SESSION_CLOSED", "OT_OUTPUT_BUSY", "OT_STALE_OUTPUT", "OT_OUTPUT_FAILED", "OT_OBJECT_LIMIT", "OT_RENDERER_ATTACHED", "OT_RENDERER_NOT_ATTACHED", "OT_INVALID_PHASE", "OT_CONTROL_PACKET_LIMIT", "OT_LEASE_LIMIT", "OT_LEASE_BYTES_LIMIT", "OT_STALE_LEASE", "OT_UNSUPPORTED_RESOURCE", "OT_STALE_FRAME", "OT_LAYOUT_LIMIT", "OT_FRAME_BUSY", "OT_FRAME_REQUEST_LIMIT", "OT_IMAGE_UNSUPPORTED_FORMAT", "OT_IMAGE_UNSUPPORTED_COLOR_SPACE", "OT_IMAGE_MALFORMED_DATA", "OT_IMAGE_DIMENSION_LIMIT", "OT_IMAGE_MEMORY_LIMIT", "OT_IMAGE_OUTPUT_TOO_SMALL", "OT_IMAGE_UNSUPPORTED_FEATURE", "OT_IMAGE_BUSY", "OT_VIDEO_FAILED", "OT_AUDIO_DECODE_FAILED", "OT_AUDIO_DEVICE_FAILED"]],
  NativeSceneKind: [false, ["OT_SCENE_ROOT", "OT_SCENE_BOX", "OT_SCENE_TEXT", "OT_SCENE_SLIDER", "OT_SCENE_ARROW", "OT_SCENE_EDITOR", "OT_SCENE_CUSTOM", "OT_SCENE_TEXT_VIEW", "OT_SCENE_IMAGE", "OT_SCENE_VIDEO"]],
  NativeBorderMask: [true, ["OT_BORDER_NONE", "OT_BORDER_LEFT", "OT_BORDER_BOTTOM", "OT_BORDER_RIGHT", "OT_BORDER_TOP", "OT_BORDER_ALL"]],
  NativeBorderStyle: [false, ["OT_BORDER_SINGLE", "OT_BORDER_DOUBLE", "OT_BORDER_ROUNDED", "OT_BORDER_HEAVY"]],
  NativeStyleFlags: [true, ["OT_STYLE_FLAGS_NONE", "OT_STYLE_DISABLE_FLEX_SHRINK", "OT_STYLE_CONTENT"]],
  NativeRenderOutcome: [false, ["OT_RENDER_PRESENTED", "OT_RENDER_PENDING", "OT_RENDER_SKIPPED", "OT_RENDER_FAILED"]],
  NativeDrawKind: [false, ["OT_BUFFER_DRAW_CLEAR", "OT_BUFFER_DRAW_FILL", "OT_BUFFER_DRAW_TEXT", "OT_BUFFER_DRAW_CELL", "OT_BUFFER_DRAW_CELL_BLEND", "OT_BUFFER_DRAW_CHAR", "OT_BUFFER_DRAW_BOX", "OT_BUFFER_DRAW_COMPOSE", "OT_BUFFER_DRAW_RESPECT_ALPHA"]],
  NativeDrawFlags: [true, ["OT_BUFFER_DRAW_HAS_BACKGROUND", "OT_BUFFER_DRAW_HAS_SOURCE_WIDTH", "OT_BUFFER_DRAW_HAS_SOURCE_HEIGHT", "OT_BUFFER_DRAW_FIT_ELLIPSIS"]],
  NativeStyleGroup: [false, ["OT_STYLE_ENUM", "OT_STYLE_FLOAT", "OT_STYLE_VALUE", "OT_STYLE_BORDER", "OT_STYLE_DIMENSION"]],
}
const header = await Bun.file(`${root}/packages/native/include/opentui.h`).text()
const names = [...header.matchAll(/^#define (OT_\w+)/gm)].map(m => m[1])
// These exact families were inspected in the pinned header; no generic longest-
// prefix heuristic. The JSON records the selected members explicitly.
for (const [type, flags, prefix, exclude] of [
  ["NativeDirection", false, "OT_DIRECTION_", []], ["NativeFlexDirection", false, "OT_FLEX_DIRECTION_", []],
  ["NativeAlign", false, "OT_ALIGN_", []], ["NativeJustify", false, "OT_JUSTIFY_", []],
  ["NativeUnit", false, "OT_UNIT_", []], ["NativeEdge", false, "OT_EDGE_", []],
  ["NativeGutter", false, "OT_GUTTER_", []], ["NativeDisplay", false, "OT_DISPLAY_", []],
  ["NativePosition", false, "OT_POSITION_", []], ["NativeOverflow", false, "OT_OVERFLOW_", []],
  ["NativeFlexWrap", false, "OT_FLEX_WRAP_", []], ["NativeBoxSizing", false, "OT_BOX_SIZING_", []],
  ["NativeMeasureMode", false, "OT_MEASURE_", []], ["NativeLayoutKind", false, "OT_LAYOUT_", ["OT_LAYOUT_LIMIT"]],
  ["NativeSceneWrap", false, "OT_SCENE_WRAP_", []], ["NativeSceneAlign", false, "OT_SCENE_ALIGN_", []],
  ["NativeSceneHooks", true, "OT_SCENE_HOOK_", []], ["NativeSceneFrameKind", false, "OT_SCENE_FRAME_", []],
  ["NativeEditEvents", true, "OT_EDIT_", names.filter(n => !["OT_EDIT_CURSOR_CHANGED", "OT_EDIT_CONTENT_CHANGED", "OT_EDIT_HISTORY_CURSOR_CHANGED"].includes(n))],
  ["NativeCapabilities", true, "OT_CAP_", []], ["NativeInputModifiers", true, "OT_INPUT_MOD_", []],
  ["NativeImageFormat", false, "OT_IMAGE_FORMAT_", []], ["NativeImageFilter", false, "OT_IMAGE_FILTER_", []],
  ["NativeClipboardCopy", false, "OT_CLIPBOARD_COPY_", []], ["NativeClipboardStart", false, "OT_CLIPBOARD_START_", []],
  ["NativeClipboardOperation", false, "OT_CLIPBOARD_OPERATION_", []], ["NativeWidthMethod", false, "OT_WIDTH_METHOD_", []],
] as [string, boolean, string, string[]][]) families[type] = [flags, names.filter(n => n.startsWith(prefix) && !exclude.includes(n))]
function canonical(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(canonical)
  if (value !== null && typeof value === "object") return Object.fromEntries(Object.entries(value).sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0).map(([k, v]) => [k, canonical(v)]))
  return value
}
// Review aid consumes the compiler-produced normalized model, never parses C.
// On a future recipe, produce/review that fresh model before accepting policies.
const model = await Bun.file(new URL("../../Bbt.OpenTui/Interop/Generated/abi-model.json", import.meta.url)).json()
const reviewedSignatures = Object.fromEntries(Object.entries({ ...model.functions, ...model.callbacks }).map(([name, fn]) => [name, createHash("sha256").update(JSON.stringify(canonical(fn))).digest("hex")]))
console.log(JSON.stringify({
  sourceCommit: "d4a2af24ba50636da5f222367f91746a1bf89644",
  reviewedPointerSource: { path: "packages/core/scripts/native-abi-pointers.ts", sha256: createHash("sha256").update(await Bun.file(source).bytes()).digest("hex") },
  notes: "C# raw unmanaged pointers, not TS FFI buffer/ptr. Version initializers have no semantic defaults. No blanket nested output initialization. Raw audio had no legacy managed declarations; its broader #123 audit is separate.",
  reviewedSignatures, pointers, addresses, enums: Object.fromEntries(Object.entries(families).map(([name, [flags, members]]) => [name, {flags, members}]))
}, null, 2))
