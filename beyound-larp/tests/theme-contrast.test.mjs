import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import path from 'node:path'
import test from 'node:test'
import { fileURLToPath } from 'node:url'
import { THEME_PRESETS, THEME_TOKEN_KEYS } from '../src/lib/theme.ts'

const here = path.dirname(fileURLToPath(import.meta.url))
const stylesDir = path.resolve(here, '..', 'src', 'styles')

const rgb = (hex) => hex.match(/[a-f0-9]{2}/gi).map((p) => parseInt(p, 16) / 255)
const mix = (a, b, w) => a.map((c, i) => c * w + b[i] * (1 - w))

function luminance(channels) {
  const [r, g, b] = channels.map((c) =>
    c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4,
  )
  return 0.2126 * r + 0.7152 * g + 0.0722 * b
}

function assertReadable(label, fg, bg, min = 4.5) {
  const l1 = luminance(fg)
  const l2 = luminance(bg)
  const ratio = (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05)
  assert.ok(ratio >= min, `${label} contrast ${ratio.toFixed(2)} < ${min}`)
}

test('tokens.css matches theme.ts across all 4 presets and 14 tokens', () => {
  const css = readFileSync(path.join(stylesDir, 'tokens.css'), 'utf8')
  assert.deepEqual(
    THEME_PRESETS.map((p) => p.id),
    ['vice', 'ember', 'obsidian', 'paper'],
  )
  for (const preset of THEME_PRESETS) {
    const block = css.split(`[data-theme="${preset.id}"] {`)[1]?.split('}')[0]
    assert.ok(block, `missing CSS block for theme ${preset.id}`)
    assert.ok(block.includes(`color-scheme: ${preset.scheme};`))
    assert.deepEqual(Object.keys(preset.tokens).sort(), [...THEME_TOKEN_KEYS].sort())
    for (const [key, value] of Object.entries(preset.tokens)) {
      assert.ok(
        block.includes(`--${key}: ${value};`),
        `theme ${preset.id} token --${key} mismatch`,
      )
    }
  }
})

test('every theme satisfies WCAG AA >= 4.5:1 contrast on primary surfaces', () => {
  for (const { id, tokens } of THEME_PRESETS) {
    assertReadable(`${id} accent-fg/accent`, rgb(tokens['accent-fg']), rgb(tokens.accent))
    for (const surface of ['bg', 'bg-elevated', 'surface', 'surface-hover']) {
      for (const fg of ['fg', 'fg-muted']) {
        assertReadable(`${id} ${fg}/${surface}`, rgb(tokens[fg]), rgb(tokens[surface]))
      }
    }
    const page = mix(rgb(tokens['bg-elevated']), rgb(tokens.surface), 0.82)
    assertReadable(`${id} fg-muted/page`, rgb(tokens['fg-muted']), page)
    for (const status of ['ok', 'warn', 'danger']) {
      for (const surface of ['bg', 'bg-elevated']) {
        assertReadable(`${id} ${status}/${surface}`, rgb(tokens[status]), rgb(tokens[surface]))
      }
    }
  }
})

test('shell.css and components.css contain zero hardcoded hex colors', () => {
  for (const file of ['shell.css', 'components.css']) {
    const css = readFileSync(path.join(stylesDir, file), 'utf8')
    const matches = css.match(/#[0-9a-fA-F]{3,8}\b/g)
    assert.equal(matches, null, `${file} must not hardcode hex colors: ${matches?.join(', ')}`)
  }
})
