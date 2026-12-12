import { describe, expect, it } from 'vitest'
import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
type Rgb = readonly [number, number, number]
type Oklch = { l: number; c: number; h: number }
type Tokens = { [name: string]: Oklch }

function tokensIn(selector: string): Tokens {
  const path = ['src/index.css', 'backup-frontend/src/index.css'].map(p => resolve(p)).find(p => existsSync(p)) ?? resolve('src/index.css')
  const css = readFileSync(path, 'utf8')
  const start = css.indexOf(selector)
  const block = css.slice(start, css.indexOf('}', start))
  const out: Tokens = {}
  for (const m of block.matchAll(/--([\w-]+):\s*oklch\(([\d.]+)(?:\s+([\d.]+))?(?:\s+([\d.]+))?\)/g)) {
    out[m[1]!] = { l: Number(m[2]), c: Number(m[3] ?? 0), h: Number(m[4] ?? 0) }
  }
  return out
}


function linear(t: Oklch): Rgb {
  const rad = (t.h * Math.PI) / 180
  const a = t.c * Math.cos(rad)
  const b = t.c * Math.sin(rad)
  const x = (t.l + 0.3963377774 * a + 0.2158037573 * b) ** 3
  const y = (t.l - 0.1055613458 * a - 0.0638541728 * b) ** 3
  const z = (t.l - 0.0894841775 * a - 1.2914855480 * b) ** 3
  const r = 4.0767416621 * x - 3.3077115913 * y + 0.2309699292 * z
  const g = -1.2684380046 * x + 2.6097574011 * y - 0.3413193965 * z
  const bl = -0.0041960863 * x - 0.7034186147 * y + 1.7076147010 * z
  return [r, g, bl]
}

function ratio(fg: Rgb, bg: Rgb): number {
  const lum = (v: Rgb) => 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2]
  const hi = Math.max(lum(fg), lum(bg))
  const lo = Math.min(lum(fg), lum(bg))
  return (hi + 0.05) / (lo + 0.05)
}

function over(fg: Rgb, alpha: number, bg: Rgb): Rgb {
  const enc = (v: number) => (0.0031308 > v ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055)
  const dec = (v: number) => (0.04045 > v ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4)
  const blend = (i: number) => dec(alpha * enc(fg[i]!) + (1 - alpha) * enc(bg[i]!))
  return [blend(0), blend(1), blend(2)]
}

describe('light theme text contrast', () => {
  const light = tokensIn(':root {')
  it('muted-foreground passes 4.5:1 on every surface it renders on', () => {
    const fg = linear(light['muted-foreground']!)
    for (const name of ['background', 'card', 'popover', 'muted', 'secondary', 'accent', 'sidebar']) {
      expect(ratio(fg, linear(light[name]!)), name).toBeGreaterThanOrEqual(4.5)
    }
  })
  it('destructive text passes 4.5:1 on white, muted, and its own 10 and 20 percent tints', () => {
    const fg = linear(light['destructive']!)
    const bases = [light['background']!, light['muted']!]
    for (const base of bases) {
      const bg = linear(base)
      expect(ratio(fg, bg)).toBeGreaterThanOrEqual(4.5)
      expect(ratio(fg, over(fg, 0.1, bg))).toBeGreaterThanOrEqual(4.5)
      expect(ratio(fg, over(fg, 0.2, bg))).toBeGreaterThanOrEqual(4.5)
    }
  })
  it('dark theme tokens are unchanged', () => {
    const dark = tokensIn(':root.dark {')
    expect(dark['muted-foreground']).toEqual({ l: 0.708, c: 0, h: 0 })
    expect(dark['destructive']).toEqual({ l: 0.704, c: 0.191, h: 22.216 })
  })
})