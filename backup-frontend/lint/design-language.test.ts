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
  rules: { 'design-language/no-raw-table': 'warn', 'design-language/no-base-control': 'warn', 'design-language/no-em-dash': 'warn', 'design-language/no-comments': 'warn', 'design-language/no-literal-colors': 'warn', 'design-language/no-palette-classes': 'warn', 'design-language/no-decorative-effects': 'warn', 'design-language/no-hand-format': 'warn' },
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

describe('no-palette-classes', () => {
  it.each([
    ['plain', `<div className="bg-red-500" />`],
    ['variant', `<div className="dark:text-slate-300" />`],
    ['opacity', `<div className="border-black/50" />`],
    ['conditional', `export const A = ({ on }) => <div className={on ? 'bg-blue-100' : 'p-2'} />`],
    ['cn call', `import { cn } from '@/lib/utils'\nexport const A = ({ on }) => <div className={cn('p-2', on && 'text-green-600')} />`],
  ])('warns on a palette class in a %s', (name, source) => {
    expect(codes(`palette-${name}.tsx`, source)).toEqual([expect.stringContaining('no-palette-classes')])
  })

  it('accepts design token classes that share a palette name', () => {
    expect(codes('palette-ok.tsx', `export const A = () => <div className="bg-neutral-subtle text-muted-foreground border-destructive/30 bg-background text-success" />`)).toEqual([])
  })
})

describe('no-literal-colors', () => {
  it.each([
    ['hex class', `<div className="bg-[#ffffff]" />`],
    ['rgb class', `<div className="text-[rgb(0,0,0)]" />`],
    ['hex style', `<div style={{ color: '#fff' }} />`],
    ['named style', `<div style={{ backgroundColor: 'red' }} />`],
  ])('warns on a literal color in a %s', (name, source) => {
    expect(codes(`literal-${name}.tsx`, source)).toEqual([expect.stringContaining('no-literal-colors')])
  })

  it('accepts token classes and variable-valued styles', () => {
    expect(codes('literal-ok.tsx', `export const A = () => <div className="bg-background text-foreground" style={{ color: 'var(--foreground)', borderColor: 'currentColor' }} />`)).toEqual([])
  })
})

describe('no-decorative-effects', () => {
  it.each([
    ['gradient', `<div className="bg-gradient-to-r" />`],
    ['gradient stop', `<div className="from-muted to-background" />`],
    ['backdrop blur', `<div className="backdrop-blur" />`],
    ['blur', `<div className="blur-sm" />`],
    ['shadow', `<div className="shadow-lg" />`],
    ['drop shadow', `<div className="drop-shadow-md" />`],
  ])('warns on a %s', (name, source) => {
    expect(codes(`effect-${name}.tsx`, source)).toEqual([expect.stringContaining('no-decorative-effects')])
  })

  it('accepts flat surfaces and state transitions', () => {
    expect(codes('effect-ok.tsx', `export const A = () => <div className="bg-muted border-border shadow-none transition-colors" />`)).toEqual([])
  })
})

describe('no-hand-format', () => {
  it.each([
    ['locale string', `export const A = (n: number) => n.toLocaleString('tr-TR')\n`],
    ['locale date', `export const A = (d: Date) => d.toLocaleDateString('tr-TR')\n`],
    ['fixed digits', `export const A = (n: number) => n.toFixed(1)\n`],
    ['number format', `export const A = (n: number) => new Intl.NumberFormat('tr-TR').format(n)\n`],
    ['relative time', `export const A = (d: Date) => new Intl.RelativeTimeFormat('tr-TR').format(1, 'day')\n`],
    ['date style', `export const A = (d: Date) => new Intl.DateTimeFormat('tr-TR', { dateStyle: 'medium' }).format(d)\n`],
    ['call date style', `export const A = (d: Date) => Intl.DateTimeFormat('tr-TR', { timeStyle: 'short' }).format(d)\n`],
  ])('warns on %s', (name, source) => {
    expect(codes(`hand-${name.replaceAll(' ', '-')}.ts`, source)).toEqual([expect.stringContaining('no-hand-format')])
  })

  it('accepts the shared formatters and non-display Intl uses', () => {
    const shared = `import { formatBytes, formatDateTime } from '@/lib/format'\nexport const A = (n: number, d: Date) => [formatBytes(n), formatDateTime(d)]\n`
    const calendar = `export const A = (locale: string) => new Intl.DateTimeFormat(locale, { weekday: 'short' }).format(new Date())\n`
    const parts = `export const A = (d: Date, zone: string) => new Intl.DateTimeFormat('en-US', { timeZone: zone, year: 'numeric' }).formatToParts(d)\n`
    const zone = `export const A = () => Intl.DateTimeFormat().resolvedOptions().timeZone\n`
    expect(codes('hand-shared.ts', shared)).toEqual([])
    expect(codes('hand-calendar.ts', calendar)).toEqual([])
    expect(codes('hand-parts.ts', parts)).toEqual([])
    expect(codes('hand-zone.ts', zone)).toEqual([])
  })
})
