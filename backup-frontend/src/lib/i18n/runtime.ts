import type { SupportedLanguage } from './types'
import { sourceCatalog } from './source-catalog'

const STORAGE_KEY = 'bp_language'
const listeners = new Set<() => void>()
function savedLanguage(): SupportedLanguage {
  try { return localStorage.getItem(STORAGE_KEY) === 'en' ? 'en' : 'tr' } catch { return 'tr' }
}
let language = savedLanguage()

export function currentLanguage(): SupportedLanguage { return language }
export function syncLanguagePreference() {
  const next = savedLanguage()
  if (language === next) return
  language = next
  listeners.forEach(listener => listener())
}
export function currentLocale(): 'tr-TR' | 'en-US' { return currentLanguage() === 'tr' ? 'tr-TR' : 'en-US' }
export function subscribeLanguage(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}
export function changeLanguage(next: SupportedLanguage) {
  language = next
  try { localStorage.setItem(STORAGE_KEY, next) } catch {}
  document.documentElement.lang = next
  listeners.forEach(listener => listener())
}

const roots = new Map<string, string>()
function rootOf(text: string): string {
  let root = roots.get(text) ?? text
  while (root !== (roots.get(root) ?? root)) root = roots.get(root) ?? root
  roots.set(text, root)
  return root
}
for (const entry of Object.values(sourceCatalog)) {
  if (!entry.tr || !entry.en) continue
  for (const text of [entry.tr, entry.en]) if (!roots.has(text)) roots.set(text, text)
  roots.set(rootOf(entry.tr), rootOf(entry.en))
}
const longest = new Map<string, string>()
for (const text of roots.keys()) {
  const root = rootOf(text)
  if ((longest.get(root)?.length ?? 0) < text.length) longest.set(root, text)
}
export function widestTranslation(text: string): string | undefined {
  const alternative = longest.get(rootOf(text))
  return alternative === text ? undefined : alternative
}

export function tx(source: string, params?: Record<string, unknown>): string
export function tx<T>(source: T, params?: Record<string, unknown>): T | string
export function tx(source: unknown, params?: Record<string, unknown>) {
  if (typeof source !== 'string') return source
  const entry = sourceCatalog[source]
  let text = entry ? entry[currentLanguage()] : source
  if (params) {
    text = text.replace(/\{(\w+)\?([^|{}]*)\|([^{}]*)\}/g, (_, key: string, one: string, many: string) => Number(params[key]) === 1 ? one : many)
    text = text.replace(/\{(\w+)\}/g, (placeholder, key: string) => String(params[key] ?? placeholder))
  }
  return text
}
