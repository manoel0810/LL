import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { readdirSync, readFileSync } from 'node:fs'
import path from 'node:path'
import test from 'node:test'
import { fileURLToPath } from 'node:url'
import Ajv2020 from 'ajv/dist/2020.js'
import addFormats from 'ajv-formats'

const here = path.dirname(fileURLToPath(import.meta.url))
const repoRoot = path.resolve(here, '..', '..')
const schemaPath = path.join(repoRoot, 'catalog', 'schema', 'runtime-v2.schema.json')
const catalogDir = path.join(repoRoot, 'catalog', 'v2')

const schema = JSON.parse(readFileSync(schemaPath, 'utf8'))
const ajv = new Ajv2020({ allErrors: true, strict: false })
addFormats(ajv)
const validateManifest = ajv.compile(schema)

test('catalog/v2 index matches all manifest files and SHA-256 digests', () => {
  const index = JSON.parse(readFileSync(path.join(catalogDir, 'index.json'), 'utf8'))
  assert.equal(index.schemaVersion, 2)
  assert.ok(Array.isArray(index.runtimes) && index.runtimes.length >= 7)

  const diskFiles = readdirSync(catalogDir)
    .filter((f) => f.endsWith('.json') && f !== 'index.json')
    .sort()
  const indexedFiles = index.runtimes.map((r) => r.file).sort()
  assert.deepEqual(indexedFiles, diskFiles, 'no orphan or missing catalog files')

  for (const entry of index.runtimes) {
    const raw = readFileSync(path.join(catalogDir, entry.file))
    const text = raw.toString('utf8')
    assert.ok(!text.includes('\r\n'), `${entry.file} must use LF line endings`)

    const actualSha = createHash('sha256').update(raw).digest('hex')
    assert.equal(actualSha, entry.sha256, `SHA-256 mismatch for ${entry.file}`)

    const manifest = JSON.parse(text)
    const valid = validateManifest(manifest)
    assert.ok(
      valid,
      `Schema validation failed for ${entry.file}: ${JSON.stringify(validateManifest.errors, null, 2)}`,
    )
    assert.equal(manifest.id, entry.id)
    assert.equal(manifest.status, entry.status)
  }
})

test('vodka manifest declares delegate-launcher with direct-cli fallback', () => {
  const vodka = JSON.parse(readFileSync(path.join(catalogDir, 'vodka.json'), 'utf8'))
  assert.equal(vodka.launch.primary.mode, 'delegate-launcher')
  assert.equal(vodka.launch.primary.executable, 'vodka-launcher.exe')
  assert.equal(vodka.launch.fallback.mode, 'direct-cli')
  assert.equal(vodka.config.managedByNativeLauncher, true)
})

test('vodka-continued manifest declares delegate-launcher with direct-cli fallback', () => {
  const vc = JSON.parse(readFileSync(path.join(catalogDir, 'vodka-continued.json'), 'utf8'))
  assert.equal(vc.status, 'active')
  assert.equal(vc.launch.primary.mode, 'delegate-launcher')
  assert.equal(vc.launch.primary.executable, 'vodka-continued-launcher.exe')
  assert.equal(vc.launch.fallback.mode, 'direct-cli')
  assert.equal(vc.launch.fallback.executable, 'vodka-continued.exe')
  assert.equal(vc.config.managedByNativeLauncher, true)
  assert.equal(vc.shaderPrep.supported, true)
})
