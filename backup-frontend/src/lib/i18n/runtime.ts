import type { LanguageTexts, SupportedLanguage } from './types'

const STORAGE_KEY = 'bp_language'
const listeners = new Set<() => void>()
const sources = { tr: () => import('virtual:i18n/tr'), en: () => import('virtual:i18n/en') }
const loaded: Partial<Record<SupportedLanguage, LanguageTexts>> = {}
function savedLanguage(): SupportedLanguage {
  try { return localStorage.getItem(STORAGE_KEY) === 'en' ? 'en' : 'tr' } catch { return 'tr' }
}
function saveLanguage(next: SupportedLanguage) {
  try { localStorage.setItem(STORAGE_KEY, next) } catch {}
}
let language = savedLanguage()
let wanted = language
let failed: SupportedLanguage | null = null

export function currentLanguage(): SupportedLanguage { return language }
export function failedLanguage() { return failed }
export async function loadLanguage(next: SupportedLanguage) {
  loaded[next] ??= (await sources[next]()).default
}
function notify() { listeners.forEach(listener => listener()) }
function show(next: SupportedLanguage, save: boolean) {
  wanted = next
  const apply = () => {
    if (wanted !== next) return
    language = next
    if (save) saveLanguage(next)
    document.documentElement.lang = next
    notify()
  }
  if (loaded[next]) return apply()
  void loadLanguage(next).then(apply, () => {
    if (wanted !== next) return
    failed = next
    notify()
  })
}
export function changeLanguage(next: SupportedLanguage) { show(next, true) }
export function syncLanguagePreference() {
  const next = savedLanguage()
  if (language !== next) show(next, false)
}
export function reloadWithLanguage(next: SupportedLanguage) {
  saveLanguage(next)
  window.location.reload()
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
