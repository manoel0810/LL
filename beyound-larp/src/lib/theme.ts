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
      bg: '#0b0714',
      'bg-elevated': '#140d21',
      surface: '#1d132e',
      'surface-hover': '#291c40',
      border: '#32224c',
      'border-strong': '#5a3880',
      fg: '#fff6fb',
      'fg-muted': '#c4b1d8',
      'fg-subtle': '#8771a1',
      accent: '#ff4d8d',
      'accent-fg': '#160510',
      ok: '#2ee6c5',
      warn: '#ffb454',
      danger: '#ff5c6c',
    },
  },
  {
    id: 'ember',
    labelKey: 'theme.ember',
    scheme: 'dark',
    tokens: {
      bg: '#0c0b0a',
      'bg-elevated': '#141210',
      surface: '#1c1917',
      'surface-hover': '#26221f',
      border: '#2a2522',
      'border-strong': '#433b35',
      fg: '#f5f2ee',
      'fg-muted': '#a89f96',
      'fg-subtle': '#736a62',
      accent: '#f97316',
      'accent-fg': '#140900',
      ok: '#4ade80',
      warn: '#fbbf24',
      danger: '#f87171',
    },
  },
  {
    id: 'obsidian',
    labelKey: 'theme.obsidian',
    scheme: 'dark',
    tokens: {
      bg: '#0c0c0c',
      'bg-elevated': '#121212',
      surface: '#181818',
      'surface-hover': '#222222',
      border: '#262626',
      'border-strong': '#3e3e3e',
      fg: '#f2f2f2',
      'fg-muted': '#a3a3a3',
      'fg-subtle': '#6e6e6e',
      accent: '#f5f5f5',
      'accent-fg': '#0c0c0c',
      ok: '#7fa68a',
      warn: '#bfa06c',
      danger: '#bf7575',
    },
  },
  {
    id: 'paper',
    labelKey: 'theme.paper',
    scheme: 'light',
    tokens: {
      bg: '#f7f6f3',
      'bg-elevated': '#fdfdfc',
      surface: '#efede8',
      'surface-hover': '#e5e2db',
      border: '#dedbd4',
      'border-strong': '#b5b0a6',
      fg: '#141413',
      'fg-muted': '#52504c',
      'fg-subtle': '#827f78',
      accent: '#141413',
      'accent-fg': '#fdfdfc',
      ok: '#3f6b4b',
      warn: '#7e5b20',
      danger: '#943d3d',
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
