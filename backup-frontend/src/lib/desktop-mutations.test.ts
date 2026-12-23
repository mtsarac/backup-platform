import { readFileSync, readdirSync } from 'node:fs'
import { join, relative, resolve, sep } from 'node:path'
import { describe, expect, it } from 'vitest'

const frontendRoot = resolve(import.meta.dirname, '../..')
const sourceRoot = resolve(frontendRoot, 'src')
const mutatingRequest = /method:\s*['"](?:POST|PUT|PATCH|DELETE)['"]/
const mutationWrappers: Record<string, number> = { useChannelMutation: 0, useDeletionMutation: 0, useTransportMutation: 0, useCleanupMutation: 1 }

const directCallExceptions: Record<string, Record<string, string>> = {
  prepareDownload: { 'src/features/shares/share-download.tsx': 'the download control is hidden below 1024 px', 'src/features/artifacts/artifact-download.tsx': 'the download control is hidden below 1024 px' },
  createEnrollmentToken: { 'src/features/first-backup/computer-step.tsx': 'the first backup page is hidden below 1024 px', 'src/features/agents/add-agent-dialog.tsx': 'the dialog checks isLargeScreen before the call' },
  revokeEnrollmentToken: { 'src/features/agents/add-agent-dialog.tsx': 'the dialog checks isLargeScreen before the call' },
  createFileBrowse: { 'src/features/file-browsing/hooks.ts': 'runs inside the file browse mutation' },
  cancelUserDeletion: { 'src/pages/platform/platform-users-page.tsx': 'the row menu is hidden below 1024 px' },
  enableUser: { 'src/pages/platform/platform-users-page.tsx': 'the row menu is hidden below 1024 px' },
  storeDatabaseLogin: { 'src/features/restores/stored-login-panel.tsx': 'the restore wizard is hidden below 1024 px' },
}

function sourceFiles(directory: string): string[] {
  return readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const path = join(directory, entry.name)
    if (entry.isDirectory()) return sourceFiles(path)
    return /\.(ts|tsx)$/.test(entry.name) && !/\.test\.(ts|tsx)$/.test(entry.name) ? [path] : []
  })
}

function skipLiteral(text: string, start: number): number {
  const quote = text[start]
  for (let index = start + 1; index < text.length; index += 1) {
    if (text[index] === '\\') { index += 1; continue }
    if (text[index] === quote) return index
  }
  return text.length
}

function skipTrivia(text: string, start: number): number {
  let index = start
  while (index < text.length) {
    if (/\s/.test(text[index]!)) { index += 1; continue }
    if (text.startsWith('//', index)) { const end = text.indexOf('\n', index); index = end < 0 ? text.length : end; continue }
    if (text.startsWith('/*', index)) { const end = text.indexOf('*/', index + 2); index = end < 0 ? text.length : end + 2; continue }
    break
  }
  return index
}

function valueEnd(text: string, start: number): number {
  let depth = 0
  for (let index = start; index < text.length; index += 1) {
    const char = text[index]!
    if (char === '"' || char === "'" || char === '`') { index = skipLiteral(text, index); continue }
    if (text.startsWith('//', index)) { const end = text.indexOf('\n', index); index = end < 0 ? text.length : end; continue }
    if (text.startsWith('/*', index)) { const end = text.indexOf('*/', index + 2); index = end < 0 ? text.length : end + 2; continue }
    if ('([{'.includes(char)) depth += 1
    else if (')]}'.includes(char)) {
      if (depth === 0) return index
      depth -= 1
    } else if (char === ',' && depth === 0) return index
  }
  return text.length
}

function mutationFnRanges(text: string): [number, number][] {
  const ranges: [number, number][] = []
  for (let index = 0; index < text.length; index += 1) {
    if (!text.startsWith('mutationFn', index) || /[\w$]/.test(text[index - 1] ?? '') || /[\w$]/.test(text[index + 10] ?? '')) continue
    const colon = skipTrivia(text, index + 10)
    if (text[colon] !== ':') continue
    const start = skipTrivia(text, colon + 1)
    ranges.push([start, valueEnd(text, start)])
  }
  return ranges
}

function wrapperRanges(text: string): [number, number][] {
  const ranges: [number, number][] = []
  for (const [wrapper, argumentIndex] of Object.entries(mutationWrappers)) {
    for (let index = 0; index < text.length; index += 1) {
      if (!text.startsWith(wrapper, index) || /[\w$]/.test(text[index - 1] ?? '')) continue
      const open = skipTrivia(text, index + wrapper.length)
      if (text[open] !== '(') continue
      let start = skipTrivia(text, open + 1)
      for (let argument = 0; argument < argumentIndex; argument += 1) start = skipTrivia(text, valueEnd(text, start) + 1)
      ranges.push([start, valueEnd(text, start)])
    }
  }
  return ranges
}

function exportedChangingFunctions(text: string): string[] {
  const names: string[] = []
  for (const match of text.matchAll(/export\s+(?:async\s+)?(?:function|const)\s+([A-Za-z0-9_]+)/g)) {
    const rest = text.slice(match.index)
    const next = rest.slice(1).search(/export\s+(?:async\s+)?(?:function|const)\s+/)
    const chunk = next < 0 ? rest : rest.slice(0, next + 1)
    if (mutatingRequest.test(chunk)) names.push(match[1]!)
  }
  return names
}

function directCalls(text: string, changing: ReadonlySet<string>): { name: string; index: number }[] {
  const hits: { name: string; index: number }[] = []
  for (let index = 0; index < text.length; index += 1) {
    const char = text[index]!
    if (char === '"' || char === "'" || char === '`') { index = skipLiteral(text, index); continue }
    if (text.startsWith('//', index)) { const end = text.indexOf('\n', index); index = end < 0 ? text.length : end; continue }
    if (text.startsWith('/*', index)) { const end = text.indexOf('*/', index + 2); index = end < 0 ? text.length : end + 2; continue }
    const match = /^[A-Za-z_$][\w$]*/.exec(text.slice(index))
    if (!match || (index > 0 && /[\w$]/.test(text[index - 1]!))) continue
    const name = match[0]
    if (changing.has(name) && text[skipTrivia(text, index + name.length)] === '(') hits.push({ name, index })
    index += name.length - 1
  }
  return hits
}

describe('desktop-only coverage of changing calls', () => {
  it('keeps every changing api call inside a mutation or a named exception', () => {
    const files = sourceFiles(sourceRoot)
    const changing = new Set(files.filter(file => /(^|\/)api\.ts$/.test(file)).flatMap(file => exportedChangingFunctions(readFileSync(file, 'utf8'))))
    expect(changing.size).toBeGreaterThan(20)
    const unaccounted = files
      .filter(file => !/(^|\/)api\.ts$/.test(file))
      .flatMap(file => {
        const text = readFileSync(file, 'utf8')
        const path = relative(frontendRoot, file).split(sep).join('/')
        const ranges = [...mutationFnRanges(text), ...wrapperRanges(text)]
        return directCalls(text, changing)
          .filter(call => !ranges.some(([start, end]) => call.index > start && call.index < end))
          .filter(call => !(path in (directCallExceptions[call.name] ?? {})))
          .map(call => `${call.name} at ${path}:${text.slice(0, call.index).split('\n').length}`)
      })
    expect(unaccounted).toEqual([])
  })
})
