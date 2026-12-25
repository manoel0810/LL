import assert from 'node:assert/strict'
import { readdirSync, readFileSync } from 'node:fs'
import path from 'node:path'
import test from 'node:test'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
const localesDir = path.resolve(here, '..', 'locales')

function extractPlaceholders(value) {
  return [...value.matchAll(/\{([a-zA-Z0-9_]+)\}/g)].map((m) => m[1]).sort()
}

test('locale catalogs have metadata, 100% key parity, and named placeholders only', () => {
  const files = readdirSync(localesDir).filter((f) => f.endsWith('.json')).sort()
  assert.ok(files.includes('pt-BR.json'))
  assert.ok(files.includes('en-US.json'))

  const baseline = JSON.parse(readFileSync(path.join(localesDir, 'pt-BR.json'), 'utf8'))
  const baseKeys = Object.keys(baseline).filter((k) => k !== '_meta').sort()

  for (const file of files) {
    const data = JSON.parse(readFileSync(path.join(localesDir, file), 'utf8'))
    assert.ok(data._meta?.code && data._meta?.nativeName, `${file} missing _meta`)
    const keys = Object.keys(data).filter((k) => k !== '_meta').sort()
    assert.deepEqual(keys, baseKeys, `${file} key parity mismatch against pt-BR.json`)

    for (const key of baseKeys) {
      const value = data[key]
      assert.equal(typeof value, 'string', `${file}:${key} must be string`)
      assert.ok(!/\{\d+\}/.test(value), `${file}:${key} must not use positional placeholders`)
      assert.deepEqual(
        extractPlaceholders(value),
        extractPlaceholders(baseline[key]),
        `${file}:${key} placeholder mismatch`,
      )
    }
  }
})
