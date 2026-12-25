import type { LanguageTexts, SupportedLanguage } from './types'

const STORAGE_KEY = 'bp_language'
const listeners = new Set<() => void>()
const sources = { tr: () => import('virtual:i18n/tr'), en: () => import('virtual:i18n/en') }
const loaded: Partial<Record<SupportedLanguage, LanguageTexts>> = {}
function savedLanguage(): SupportedLanguage {
  try { return localStorage.getItem(STORAGE_KEY) === 'en' ? 'en' : 'tr' } catch { return 'tr' }
}
let language = savedLanguage()
let wanted = language

export function currentLanguage(): SupportedLanguage { return language }
export async function loadLanguage(next: SupportedLanguage) {
  loaded[next] ??= (await sources[next]()).default
}
function apply(next: SupportedLanguage) {
  language = next
  document.documentElement.lang = next
  listeners.forEach(listener => listener())
}
function choose(next: SupportedLanguage) {
  try { localStorage.setItem(STORAGE_KEY, next) } catch {}
  apply(next)
}
export function changeLanguage(next: SupportedLanguage): Promise<void> | undefined {
  wanted = next
  if (loaded[next]) {
    choose(next)
    return undefined
  }
  return loadLanguage(next).then(
    () => { if (wanted === next) choose(next) },
    error => { if (wanted === next) throw error },
  )
}
export function syncLanguagePreference() {
  const next = savedLanguage()
  if (language === next || !loaded[next]) return
  wanted = next
  apply(next)
}
export function currentLocale(): 'tr-TR' | 'en-US' { return currentLanguage() === 'tr' ? 'tr-TR' : 'en-US' }
export function subscribeLanguage(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

function lookup(table: Record<string, string> | undefined, key: string) {
  return table && Object.hasOwn(table, key) ? table[key] : undefined
}
export function widestTranslation(text: string): string | undefined {
  return lookup(loaded[language]?.wider, text)
}

export function tx(source: string, params?: Record<string, unknown>): string
export function tx<T>(source: T, params?: Record<string, unknown>): T | string
export function tx(source: unknown, params?: Record<string, unknown>) {
  if (typeof source !== 'string') return source
  let text = lookup(loaded[language]?.texts, source) ?? source
  if (params) {
    text = text.replace(/\{(\w+)\?([^|{}]*)\|([^{}]*)\}/g, (_, key: string, one: string, many: string) => Number(params[key]) === 1 ? one : many)
    text = text.replace(/\{(\w+)\}/g, (placeholder, key: string) => String(params[key] ?? placeholder))
  }
  return text
}
