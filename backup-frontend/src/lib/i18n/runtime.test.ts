import { describe, expect, it } from 'vitest'
import { sourceCatalog } from './source-catalog'
import { changeLanguage, widestTranslation } from './runtime'

describe('widestTranslation', () => {
  it('reserves the same width for both languages of every label in the catalog', () => {
    const labels = Object.values(sourceCatalog).filter(({ tr, en }) => tr.length <= 80 && en.length <= 80 && !`${tr}${en}`.includes('{'))
    const reserved = (language: 'tr' | 'en') => {
      changeLanguage(language)
      return labels.map(label => widestTranslation(label[language]) ?? label[language])
    }
    expect(labels.length).toBeGreaterThan(3000)
    expect(reserved('en')).toEqual(reserved('tr'))
  })
})
