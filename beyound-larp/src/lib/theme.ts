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

export function isThemeId(value: string | null | undefined): value is ThemeId {
  return THEME_PRESETS.some((p) => p.id === value)
}

export function loadSavedTheme(): ThemeId {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    return isThemeId(raw) ? raw : 'vice'
  } catch {
    return 'vice'
  }
}

export function applyTheme(id: ThemeId): void {
  if (typeof document !== 'undefined') {
    document.documentElement.dataset.theme = id
  }
  try {
    localStorage.setItem(STORAGE_KEY, id)
  } catch {
    // Ignore storage errors in restricted environments.
  }
}
