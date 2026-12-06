import { execFileSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { afterAll, describe, expect, it } from 'vitest'

const root = path.resolve(import.meta.dirname, '..')
const plugin = path.join(import.meta.dirname, 'design-language.js')
const oxlint = path.join(root, 'node_modules/.bin/oxlint')
const work = mkdtempSync(path.join(tmpdir(), 'design-language-'))

writeFileSync(path.join(work, '.oxlintrc.json'), JSON.stringify({
  plugins: ['react'],
  jsPlugins: [plugin],
  rules: { 'design-language/no-raw-table': 'warn', 'design-language/no-base-control': 'warn', 'design-language/no-em-dash': 'warn', 'design-language/no-comments': 'warn' },
}))

afterAll(() => rmSync(work, { recursive: true, force: true }))

const lint = (name: string, source: string) => {
  const file = path.join(work, 'src', 'features', name)
  mkdirSync(path.dirname(file), { recursive: true })
  writeFileSync(file, source)
  let out = ''
  try {
    out = execFileSync(oxlint, ['-c', path.join(work, '.oxlintrc.json'), '--format', 'json', file], { cwd: work, encoding: 'utf8' })
  } catch (e) {
    out = (e as { stdout: string }).stdout
  }
  const diagnostics = JSON.parse(out).diagnostics as { code: string; severity: string; message: string }[]
  return diagnostics.filter((d) => d.code.includes('design-language'))
}

const codes = (name: string, source: string) => lint(name, source).map((d) => d.code)

describe('design-language lint rules', () => {
  it.each(['table', 'thead', 'tbody', 'tr', 'td', 'th'])('warns on raw <%s>', (tag) => {
    const found = lint(`raw-${tag}.tsx`, `export const A = () => <${tag} />\n`)
    expect(found).toHaveLength(1)
    expect(found[0].code).toContain('no-raw-table')
    expect(found[0].severity).toBe('warning')
  })

  it.each(['button', 'input', 'select', 'textarea', 'dialog', 'h1'])('warns on raw <%s>', (tag) => {
    expect(codes(`raw-${tag}.tsx`, `export const A = () => <${tag} />\n`)).toEqual([expect.stringContaining('no-base-control')])
  })

  it('warns on a hand-styled card surface', () => {
    expect(codes('card.tsx', `export const A = () => <div className="rounded-xl border bg-muted p-4" />\n`)).toHaveLength(1)
    expect(codes('card2.tsx', `export const A = () => <div className="p-2 bg-card" />\n`)).toHaveLength(1)
  })

  it('warns on locally defined base components', () => {
    expect(codes('def.tsx', `function Card() { return null }\nconst Button = () => null\nexport { Card, Button }\n`)).toHaveLength(2)
  })

  it('warns on direct Base UI imports', () => {
    expect(codes('base.tsx', `import { Button } from '@base-ui/react/button'\nexport { Button }\n`)).toHaveLength(1)
  })

  it('accepts shared components and plain layout', () => {
    const source = `import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
export const A = () => <div className="flex gap-2 rounded-md"><Card><Button>Go</Button></Card><span className="border" /></div>
`
    expect(codes('ok.tsx', source)).toEqual([])
  })

  it('accepts components that merely contain a base name', () => {
    expect(codes('names.tsx', `export function ComputersCardList() { return <ul /> }\n`)).toEqual([])
  })

  it.each([
    ['string literal', `export const A = 'a \u2014 b'\n`],
    ['jsx text', `export const A = () => <span>a \u2014 b</span>\n`],
    ['template literal', 'export const A = `a \u2014 b`\n'],
    ['unicode escape', `export const A = '\\u2014'\n`],
    ['jsx attribute', `export const A = () => <span title="a \u2014 b" />\n`],
  ])('rejects an em dash in a %s', (name, source) => {
    expect(codes(`dash-${name.replace(' ', '-')}.tsx`, source)).toEqual([expect.stringContaining('no-em-dash')])
  })

  it('accepts hyphens and en dashes', () => {
    expect(codes('dash-ok.tsx', `export const A = () => <span>a - b \u2013 c</span>\n`)).toEqual([])
  })

  it.each([
    ['line', `// note\nexport const A = 1\n`],
    ['block', `/* note */\nexport const A = 1\n`],
    ['doc', `/** note */\nexport const A = 1\n`],
    ['trailing', `export const A = 1 // note\n`],
    ['jsx', `export const A = () => <div>{/* note */}</div>\n`],
  ])('rejects a %s comment', (name, source) => {
    expect(codes(`comment-${name}.tsx`, source)).toEqual([expect.stringContaining('no-comments')])
  })

  it('accepts tooling directives and comment-like text', () => {
    const source = `/// <reference lib="es2024.promise" />
// @ts-expect-error tooling
const a: number = 'x'
// oxlint-disable-next-line no-unused-vars
const b = 1
export const A = () => <a href="http://example.com">{'// not a comment'}{a}{b}</a>
`
    expect(codes('comment-ok.tsx', source)).toEqual([])
  })
})
