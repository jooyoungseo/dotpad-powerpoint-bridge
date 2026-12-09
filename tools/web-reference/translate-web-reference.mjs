// Produces reference braille cells with the *web* version's actual engine
// (DotPad Web SDK 3.0.5 ttb-engine.wasm, explicit Liblouis engine = 2), exactly as
// jy-a11y 1.3.10 transport.js calls it: op singleOptions with
// options [language, grade, 2, 20, 10, 7, 0, 1, 0, 0, 0] and whitespace normalized.
// The web engine returns standard braille bytes (bit0 = dot1).
//
// Usage: node translate-web-reference.mjs <path-to-ttb-engine.mjs> <corpus.json> <out.json>
import { readFile, writeFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const [enginePath, corpusPath, outPath] = process.argv.slice(2);
if (!enginePath || !corpusPath || !outPath) {
  console.error('usage: node translate-web-reference.mjs <ttb-engine.mjs> <corpus.json> <out.json>');
  process.exit(2);
}
const { default: create } = await import(pathToFileURL(enginePath).href);
const engine = await create();
const corpus = JSON.parse(await readFile(corpusPath, 'utf8'));
const tables = [
  { id: 'en-ueb-g2', language: 5, grade: 2 },
  { id: 'en-ueb-g1', language: 5, grade: 1 },
  { id: 'ko-g2', language: 10, grade: 2 },
];
const results = {};
for (const table of tables) {
  results[table.id] = {};
  for (const raw of corpus.items) {
    const text = raw.replace(/\s+/gu, ' ').trim();
    const request = { op: 'singleOptions', text, options: [table.language, table.grade, 2, 20, 10, 7, 0, 1, 0, 0, 0] };
    const pointer = engine.ccall('bridgeHandleRequest', 'number', ['string'], [JSON.stringify(request)]);
    let result;
    try { result = JSON.parse(engine.UTF8ToString(pointer)); } finally { engine._free(pointer); }
    results[table.id][raw] = result.ok ? result.cells.toUpperCase() : { error: result.error ?? result.code };
  }
}
await writeFile(outPath, JSON.stringify({
  engine: 'DotPad Web SDK 3.0.5 ttb-engine (liblouis engine=2), as used by jy-a11y 1.3.10',
  normalization: 'whitespace collapsed to one space, trimmed',
  bitOrder: 'standard (bit0 = dot1 ... bit7 = dot8)',
  results,
}, null, 2), 'utf8');
console.log(`wrote ${outPath}`);
