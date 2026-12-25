export const THEME_TOKEN_KEYS = [
  'bg',
  'bg-elevated',
  'surface',
  'surface-hover',
  'border',
  'border-strong',
  'fg',
  'fg-muted',
  'fg-subtle',
  'accent',
  'accent-fg',
  'ok',
  'warn',
  'danger',
] as const

export type ThemeTokenKey = (typeof THEME_TOKEN_KEYS)[number]
export type ThemeTokens = Record<ThemeTokenKey, string>
export type ThemeId = 'vice' | 'ember' | 'obsidian' | 'paper'

export interface ThemePreset {
  id: ThemeId
  labelKey: string
  scheme: 'dark' | 'light'
  tokens: ThemeTokens
}

export const THEME_PRESETS: readonly ThemePreset[] = [
  {
    id: 'vice',
    labelKey: 'theme.vice',
    scheme: 'dark',
    tokens: {
      bg: '#0b0814',
      'bg-elevated': '#140f24',
      surface: '#1f1736',
      'surface-hover': '#2c214a',
      border: '#3d2e63',
      'border-strong': '#654b9e',
      fg: '#ffffff',
      'fg-muted': '#d3c4e6',
      'fg-subtle': '#9e8bb8',
      accent: '#ff4d94',
      'accent-fg': '#16040e',
      ok: '#34f5c5',
      warn: '#ffbe55',
      danger: '#ff6478',
    },
  },
  {
    id: 'ember',
    labelKey: 'theme.ember',
    scheme: 'dark',
    tokens: {
      bg: '#0d0b0a',
      'bg-elevated': '#171311',
      surface: '#221c19',
      'surface-hover': '#302722',
      border: '#40352e',
      'border-strong': '#615046',
      fg: '#faf6f2',
      'fg-muted': '#c9beb4',
      'fg-subtle': '#968a7f',
      accent: '#ff7a26',
      'accent-fg': '#170900',
      ok: '#4ade80',
      warn: '#fbbf24',
      danger: '#ff6b6b',
    },
  },
  {
    id: 'obsidian',
    labelKey: 'theme.obsidian',
    scheme: 'dark',
    tokens: {
      bg: '#0a0a0c',
      'bg-elevated': '#141418',
      surface: '#1e1e24',
      'surface-hover': '#2a2a32',
      border: '#383844',
      'border-strong': '#565666',
      fg: '#fafafa',
      'fg-muted': '#c4c4cf',
      'fg-subtle': '#8e8e9c',
      accent: '#f5f5f7',
      'accent-fg': '#0a0a0c',
      ok: '#4ade80',
      warn: '#fbbf24',
      danger: '#f87171',
    },
  },
  {
    id: 'paper',
    labelKey: 'theme.paper',
    scheme: 'light',
    tokens: {
      bg: '#f4f3ef',
      'bg-elevated': '#ffffff',
      surface: '#eae8e1',
      'surface-hover': '#dfdcd3',
      border: '#c8c4b8',
      'border-strong': '#999487',
      fg: '#121211',
      'fg-muted': '#474540',
      'fg-subtle': '#6b6860',
      accent: '#18181b',
      'accent-fg': '#ffffff',
      ok: '#157347',
      warn: '#9a5400',
      danger: '#be123c',
    },
  },
]

const STORAGE_KEY = 'beyound-larp.theme'
const OVERRIDES_KEY = 'beyound-larp.theme-overrides'

export interface ThemeState {
  preset: ThemeId
  overrides: Partial<ThemeTokens>
}

export function isThemeId(value: string | null | undefined): value is ThemeId {
  return THEME_PRESETS.some((p) => p.id === value)
}

function isValidHexColor(value: unknown): value is string {
  return typeof value === 'string' && /^#[0-9a-fA-F]{6}$/.test(value.trim())
}

export function getPresetTokens(id: ThemeId): ThemeTokens {
  const found = THEME_PRESETS.find((p) => p.id === id) ?? THEME_PRESETS[0]
  return { ...found.tokens }
}

export function loadSavedTheme(): ThemeId {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    return isThemeId(raw) ? raw : 'vice'
  } catch {
    return 'vice'
  }
}

export function loadThemeState(): ThemeState {
  const preset = loadSavedTheme()
  const overrides: Partial<ThemeTokens> = {}
  try {
    const raw = localStorage.getItem(OVERRIDES_KEY)
    if (raw) {
      const parsed = JSON.parse(raw) as Record<string, unknown>
      for (const key of THEME_TOKEN_KEYS) {
        if (isValidHexColor(parsed[key])) {
          overrides[key] = parsed[key].trim().toLowerCase()
        }
      }
    }
  } catch {
    // Ignore malformed local storage overrides.
  }
  return { preset, overrides }
}

export function applyThemeState(state: ThemeState): void {
  if (typeof document !== 'undefined') {
    const root = document.documentElement
    root.dataset.theme = state.preset
    for (const key of THEME_TOKEN_KEYS) {
      const val = state.overrides[key]
      if (isValidHexColor(val)) {
        root.style.setProperty(`--${key}`, val.trim().toLowerCase())
      } else {
        root.style.removeProperty(`--${key}`)
      }
    }
  }
  try {
    localStorage.setItem(STORAGE_KEY, state.preset)
    if (Object.keys(state.overrides).length > 0) {
      localStorage.setItem(OVERRIDES_KEY, JSON.stringify(state.overrides))
    } else {
      localStorage.removeItem(OVERRIDES_KEY)
    }
  } catch {
    // Ignore storage errors in restricted environments.
  }
}

export function applyTheme(id: ThemeId): void {
  applyThemeState({ preset: id, overrides: {} })
}

export function resetThemeOverrides(preset: ThemeId): ThemeState {
  const next: ThemeState = { preset, overrides: {} }
  applyThemeState(next)
  return next
}

function relativeLuminance(hex: string): number {
  const clean = hex.trim().replace('#', '')
  const channels = [0, 2, 4].map((i) => {
    const v = parseInt(clean.slice(i, i + 2), 16) / 255
    return v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4
  })
  return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2]
}

export function contrastRatio(hexA: string, hexB: string): number {
  if (!isValidHexColor(hexA) || !isValidHexColor(hexB)) return 1
  const l1 = relativeLuminance(hexA)
  const l2 = relativeLuminance(hexB)
  return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05)
}

export function formatCssSnippet(tokens: ThemeTokens): string {
  const lines = THEME_TOKEN_KEYS.map((key) => `  --${key}: ${tokens[key]};`)
  return `:root {\n${lines.join('\n')}\n}`
}
