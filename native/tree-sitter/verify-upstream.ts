// Optional parity reproduction; neither the build nor the package runs JavaScript.
import assert from "node:assert/strict"
import { createRequire } from "node:module"
import { join, resolve } from "node:path"
import { pathToFileURL } from "node:url"

const [checkout, dataPath] = Bun.argv.slice(2)
assert(checkout && dataPath, "Usage: bun native/tree-sitter/verify-upstream.ts <0.8.4 checkout> <scratch data directory>")
const root = resolve(checkout)
const pin = Bun.spawnSync(["git", "-C", root, "rev-parse", "HEAD"])
assert.equal(pin.stdout.toString().trim(), "d4a2af24ba50636da5f222367f91746a1bf89644")
const core = join(root, "packages/core")
const parsers = join(core, "src/lib/tree-sitter")
const requireFromUpstream = createRequire(join(core, "package.json"))
assert.equal(requireFromUpstream("web-tree-sitter/package.json").version, "0.25.10")
const { getParsers } = await import(pathToFileURL(join(parsers, "default-parsers.ts")).href)
const worker = new Worker(join(parsers, "parser.worker.ts"))

function request(type: string, payload: object, response: string) {
  return new Promise<any>((fulfilled, rejected) => {
    const timeout = setTimeout(() => rejected(new Error(`Waiting for ${response}`)), 15000)
    const listener = ({ data }: MessageEvent) => {
      if (data.type !== response && data.type !== "ERROR") return
      clearTimeout(timeout)
      worker.removeEventListener("message", listener)
      if (data.error) rejected(new Error(data.error))
      else fulfilled(data)
    }
    worker.addEventListener("message", listener)
    worker.postMessage({ type, ...payload })
  })
}

try {
  await request("INIT", { dataPath: resolve(dataPath), treeSitterWasmPath: requireFromUpstream.resolve("web-tree-sitter/tree-sitter.wasm") }, "INIT_RESPONSE")
  for (const filetypeParser of await getParsers()) worker.postMessage({ type: "ADD_FILETYPE_PARSER", filetypeParser })
  const snapshots = await Bun.file(new URL("../../Bbt.OpenTui.Tests/Fixtures/tree-sitter-opentui-0.8.4.json", import.meta.url)).json()
  let captures = 0
  for (const { filetype, source, captures: expected } of snapshots) {
    const result = await request("ONESHOT_HIGHLIGHT", { filetype, content: source, messageId: "fixture" }, "ONESHOT_HIGHLIGHT_RESPONSE")
    assert(result.hasParser, filetype)
    assert.deepEqual(result.highlights, expected, `${filetype}: ${source}`)
    captures += expected.length
  }
  console.log(`OpenTUI 0.8.4: ${snapshots.length} fixtures and ${captures} captures match`)
} finally {
  worker.terminate()
}
