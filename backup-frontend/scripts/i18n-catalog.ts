import path from 'node:path'
import { runnerImport, type Plugin } from 'vite'
import type { SupportedLanguage } from '../src/lib/i18n/types.ts'

type Catalog = Record<string, Record<SupportedLanguage, string>>

const RESERVED_LABEL_LIMIT = 80

function widestTexts(catalog: Catalog) {
  const roots = new Map<string, string>()
  const rootOf = (text: string) => {
    let root = roots.get(text) ?? text
    while (root !== (roots.get(root) ?? root)) root = roots.get(root) ?? root
    roots.set(text, root)
    return root
  }
  for (const entry of Object.values(catalog)) {
    for (const text of [entry.tr, entry.en]) if (!roots.has(text)) roots.set(text, text)
    roots.set(rootOf(entry.tr), rootOf(entry.en))
  }
  const longest = new Map<string, string>()
  for (const text of roots.keys()) {
    const root = rootOf(text)
    if ((longest.get(root)?.length ?? 0) < text.length) longest.set(root, text)
  }
  return (text: string) => longest.get(rootOf(text))!
}

function languageTexts(catalog: Catalog, language: SupportedLanguage) {
  const widestOf = widestTexts(catalog)
  const texts: [string, string][] = []
  const wider: [string, string][] = []
  for (const [key, entry] of Object.entries(catalog)) {
    const text = entry[language]
    if (text !== key) texts.push([key, text])
    const widest = widestOf(text)
    if (widest !== text && widest.length <= RESERVED_LABEL_LIMIT && !text.includes('{')) wider.push([text, widest])
  }
  return { texts: Object.fromEntries(texts), wider: Object.fromEntries(wider) }
}

export function i18nCatalog(): Plugin {
  const source = path.resolve(import.meta.dirname, '../src/lib/i18n/source-catalog.ts')
  return {
    name: 'i18n-catalog',
    resolveId: (id) => id.startsWith('virtual:i18n/') ? `\0${id}` : undefined,
    async load(id) {
      if (!id.startsWith('\0virtual:i18n/')) return
      this.addWatchFile(source)
      const { module } = await runnerImport<{ sourceCatalog: Catalog }>(source, { configFile: false })
      const language = id.endsWith('/en') ? 'en' : 'tr'
      return `export default JSON.parse(${JSON.stringify(JSON.stringify(languageTexts(module.sourceCatalog, language)))})`
    },
  }
}
