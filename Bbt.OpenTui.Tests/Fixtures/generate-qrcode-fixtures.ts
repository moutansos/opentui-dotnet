// Generate reference matrices and the Shift-JIS table from a local checkout of the exact OpenTUI pin.
import { strict as assert } from "node:assert"
import { execFileSync } from "node:child_process"
import { readFile, writeFile } from "node:fs/promises"
import { join, resolve } from "node:path"
import { pathToFileURL } from "node:url"

const commit = "d4a2af24ba50636da5f222367f91746a1bf89644"
const checkout = resolve(process.argv[2] ?? (() => { throw new Error("Pass the pinned OpenTUI checkout path") })())
const source = "packages/qrcode/src/lib"
function git(...args: string[]): string {
  return execFileSync("git", ["-C", checkout, ...args], { encoding: "utf8" }).trim()
}
assert.equal(git("rev-parse", "HEAD"), commit)
assert.equal(git("status", "--porcelain", "--", source, "LICENSE"), "")

const { QRCode, QrSegment, ErrorCorrectionLevel: Ecl } = await import(pathToFileURL(join(checkout, source, "qrcode.ts")).href)
const { SHIFT_JIS_CODE_BY_CHAR } = await import(pathToFileURL(join(checkout, source, "qrcode.shift-jis.ts")).href)
const output = join(import.meta.dir, "qrcode-opentui-0.8.4.json")
const cases: unknown[] = []

function sample(name: string, text: string, level = Ecl.M, options: Record<string, unknown> = {}, kind = "text") {
  const qr = kind === "numeric" ? QRCode.encodeSegments([QrSegment.makeNumeric(text)], level, options)
    : kind === "alpha" ? QRCode.encodeSegments([QrSegment.makeAlphanumeric(text)], level, options)
    : kind === "kanji" ? QRCode.encodeSegments([QrSegment.makeKanjiFromShiftJis(Buffer.from(text, "hex"))], level, options)
    : kind === "bytes" ? QRCode.encodeBytes(Buffer.from(text, "hex"), level, options)
    : kind === "eci" ? QRCode.encodeEciText(text, level, options)
    : kind === "gs1" ? QRCode.encodeGs1Text(text, level, options)
    : QRCode.encodeText(text, level, options)

  const bytes = Buffer.alloc(Math.ceil(qr.size * qr.size / 8))
  let index = 0
  for (const row of qr.toMatrix()) {
    for (const dark of row) {
      if (dark) bytes[index >> 3] |= 0x80 >> (index % 8)
      index++
    }
  }
  cases.push({ name, kind, text, level, options, version: qr.version, actualLevel: qr.errorCorrectionLevel,
    mask: qr.mask, identifier: qr.symbologyIdentifier, modules: bytes.toString("base64") })
}

// Inputs from qrcode.conformance.test.ts (published ISO vectors, format and version cases).
const exact = (version: number, mask: number) => ({ minVersion: version, maxVersion: version, mask, boostEcl: false, eciForUtf8: false })
sample("ISO numeric V1-M", "01234567", Ecl.M, exact(1, 2))
sample("ISO alphanumeric", "AC-42", Ecl.Q, exact(1, 3), "alpha")
sample("ISO Kanji pairs", "935fe4aa", Ecl.H, exact(1, 4), "kanji")
for (const level of Object.values(Ecl)) {
  for (let mask = 0; mask < 8; mask++) sample(`format V1-${level}-${mask}`, "A", level, exact(1, mask))
}
for (const version of [2, 7, 8, 14, 21, 32, 40]) sample(`patterns V${version}`, "A", Ecl.H, exact(version, 0))
for (const [version, level, digits] of [[1, Ecl.H, 17], [10, Ecl.Q, 364], [40, Ecl.L, 7089]] as const)
  sample(`capacity V${version}-${level}`, "1".repeat(digits), level, exact(version, 0), "numeric")
// The format-string and dark-module examples from renderables/QRCode.test.ts.
sample("ISO format string V1-L mask 4", "HELLO WORLD", Ecl.L, exact(1, 4))
sample("dark module with automatic mask", "HELLO WORLD", Ecl.M, { boostEcl: false, eciForUtf8: false })

// Exercise every version's interleaving, including both character-count width changes.
for (let version = 1; version <= 40; version++) {
  const level = [Ecl.L, Ecl.M, Ecl.Q, Ecl.H][(version - 1) % 4]
  sample(`mixed-width V${version}`, "abc!BAD37", level, exact(version, version % 8))
}
sample("UTF-8 with automatic mask and ECI", "Hello, 世界 🗺️")
sample("UTF-8 without ECI", "naïve 🌈", Ecl.L, { eciAssignment: null })
sample("Latin-1 and boost", "olé £100", Ecl.L, { byteEncoding: "iso-8859-1" })
sample("Shift-JIS bytes including half width", "東京ABC¥ｶﾅ", Ecl.Q, { byteEncoding: "shift-jis" })
sample("Kanji text", "日本語漢字東京", Ecl.Q, { kanji: true })
sample("Kanji disabled", "日本語漢字東京", Ecl.Q)
const mixed = "01234567890123456789HELLO WORLD 漢字日本語漢字日本語lowercase 😺"
sample("optimal mixed modes", mixed, Ecl.L, { kanji: true, boostEcl: false })
sample("mixed modes without optimization", mixed, Ecl.L, { kanji: true, optimize: false, boostEcl: false })
sample("automatic selection crosses a version group", "💡".repeat(100), Ecl.M)
sample("empty content", "", Ecl.M)
sample("raw binary", "00017f80feff", Ecl.H, {}, "bytes")
sample("ECI escapes and assignments", "Hé\\000026Hello, 世界\\\\!\\016384raw", Ecl.M, {}, "eci")
sample("GS1 percent rules", "10LOT%%42%17260731", Ecl.M, {}, "gs1")
sample("FNC1 first after ECI", "abc", Ecl.M, { fnc1First: true })
sample("FNC1 second after ECI", "abc", Ecl.M, { fnc1Second: { applicationIndicator: 37 } })
sample("structured append + ECI + FNC1", "abc", Ecl.M, { fnc1First: true, structuredAppend: { position: 2, total: 3, parity: 73 } })

const table = (Object.entries(SHIFT_JIS_CODE_BY_CHAR) as [string, number][])
  .sort(([a], [b]) => a.charCodeAt(0) - b.charCodeAt(0))
  .map(([character, code]) => {
    assert.equal(character.length, 1)
    return `${character.charCodeAt(0).toString(16).padStart(4, "0")}\t${code.toString(16).padStart(4, "0")}\n`
  }).join("")

async function emit(path: string, data: string) {
  if (process.argv[3] === "--check") assert.equal(await readFile(path, "utf8"), data, path)
  else await writeFile(path, data)
}

const packageDir = join(import.meta.dir, "../../Bbt.OpenTui.QrCode")
await emit(output, JSON.stringify({ commit, packing: "row-major, MSB-first, zero-padded", cases }, null, 2) + "\n")
await emit(join(packageDir, "ShiftJis.tsv"), table)
await emit(join(packageDir, "LICENSE-OPENTUI.txt"), await readFile(join(checkout, "LICENSE"), "utf8"))
console.log(`${cases.length} upstream matrices and ${Object.keys(SHIFT_JIS_CODE_BY_CHAR).length} Shift-JIS mappings`)
