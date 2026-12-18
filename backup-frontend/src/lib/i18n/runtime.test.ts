import { describe, expect, it } from 'vitest'
import { sourceCatalog } from './source-catalog'
import { widestTranslation } from './runtime'

describe('widestTranslation', () => {
  it('reserves the same width for both languages of every catalog entry', () => {
    for (const entry of Object.values(sourceCatalog)) {
      const tr = widestTranslation(entry.tr) ?? entry.tr
      const en = widestTranslation(entry.en) ?? entry.en
      expect(tr, entry.tr).toBe(en)
    }
  })
})
