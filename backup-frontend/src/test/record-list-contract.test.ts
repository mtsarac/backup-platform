import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'
import { describe, expect, it } from 'vitest'

const SOURCE_ROOT = join(import.meta.dirname, '..')

function sourceFiles(directory: string): string[] {
  return readdirSync(directory).flatMap(name => {
    const path = join(directory, name)
    if (statSync(path).isDirectory()) return sourceFiles(path)
    return name.endsWith('.tsx') && !name.includes('.test.') ? [path] : []
  })
}

const listFiles = [...sourceFiles(join(SOURCE_ROOT, 'features')), ...sourceFiles(join(SOURCE_ROOT, 'pages'))]

describe('record lists', () => {
  it('use the shared DataTable toolbar and side panel instead of local ones', () => {
    const offenders = listFiles.filter(file => {
      const source = readFileSync(file, 'utf8')
      if (!source.includes("from '@/components/data/data-table'")) return false
      return /import \{[^}]*\b(DataList|ListToolbar)\b/.test(source) || /render:[^\n]*<TechnicalDetails/.test(source)
    }).map(file => relative(SOURCE_ROOT, file))

    expect(offenders).toEqual([])
  })
})
