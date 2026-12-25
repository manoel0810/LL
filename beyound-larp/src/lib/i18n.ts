import ptBR from '../../locales/pt-BR.json'
import enUS from '../../locales/en-US.json'

export interface LocaleMeta {
  code: string
  nativeName: string
  englishName: string
}

type RawCatalog = { _meta: LocaleMeta } & Record<string, unknown>

const catalogs = new Map<string, RawCatalog>([
  ['pt-BR', ptBR as RawCatalog],
  ['en-US', enUS as RawCatalog],
])

export const DEFAULT_LOCALE = 'pt-BR'
const STORAGE_KEY = 'beyound-larp.locale'

export function listLocales(): LocaleMeta[] {
  return Array.from(catalogs.values()).map((c) => c._meta)
}

export function loadSavedLocale(): string {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    return raw && catalogs.has(raw) ? raw : DEFAULT_LOCALE
  } catch {
    return DEFAULT_LOCALE
  }
}

export function saveLocale(code: string): void {
  if (!catalogs.has(code)) return
  if (typeof document !== 'undefined') {
    document.documentElement.lang = code
  }
  try {
    localStorage.setItem(STORAGE_KEY, code)
  } catch {
    // Ignore storage errors.
  }
}

export function translate(
  locale: string,
  key: string,
  params?: Record<string, string | number>,
): string {
  const active = catalogs.get(locale)
  const fallback = catalogs.get(DEFAULT_LOCALE)
  const raw =
    (typeof active?.[key] === 'string' ? (active[key] as string) : undefined) ??
    (typeof fallback?.[key] === 'string' ? (fallback[key] as string) : undefined) ??
    `[missing:${key}]`

  if (!params) return raw
  return raw.replace(/\{([a-zA-Z0-9_]+)\}/g, (match, name: string) =>
    Object.prototype.hasOwnProperty.call(params, name) ? String(params[name]) : match,
  )
}
