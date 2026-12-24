import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { createElement } from 'react'
import { describe, expect, it } from 'vitest'
import { buttonVariants } from '@/components/ui/button-variants'
import { controlClass, rowLinkClass } from '@/components/ui/form-styles'
import { disclosureTriggerClass } from '@/components/ui/disclosure'
import { CheckField } from '@/components/ui/check-field'
import { RadioField } from '@/components/ui/radio-field'
import { render } from '@/test/render'

function sourceFile(relative: string): string {
  const path = [relative, `backup-frontend/${relative}`].map(p => resolve(p)).find(p => existsSync(p))!
  return readFileSync(path, 'utf8')
}

describe('touch target token', () => {
  const css = sourceFile('src/index.css')

  it('routes the control spacing token through a plain custom property so utilities stay dynamic', () => {
    expect(css).toContain('--spacing-control: var(--control-target)')
    expect(css).not.toContain('--spacing-control: 2rem')
  })

  it('raises the control target on coarse pointers and phone widths, and keeps dense tables compact only with a fine pointer', () => {
    expect(css).toMatch(/:root \{\s*--control-target: 2\.25rem/)
    expect(css).toMatch(/@media \(pointer: coarse\), \(max-width: 40rem\) \{\s*:root \{\s*--control-target: 2\.75rem/)
    expect(css).toMatch(/table, \[data-dense\] \{\s*--control-target: 2rem/)
    expect(css).toMatch(/@media \(pointer: coarse\), \(max-width: 40rem\) \{\s*table, \[data-dense\] \{\s*--control-target: 2\.75rem/)
    expect(css).toContain('min-width: var(--control-target)')
  })

  it('declares the coarse table target after the compact one so it wins', () => {
    const compact = css.search(/table, \[data-dense\] \{\s*--control-target: 2rem/)
    const coarse = css.search(/@media \(pointer: coarse\), \(max-width: 40rem\) \{\s*table, \[data-dense\]/)
    expect(compact).toBeGreaterThan(-1)
    expect(coarse).toBeGreaterThan(compact)
  })

  it('draws one inset focus mark for controls in tables without the ring shadow', () => {
    expect(css).toMatch(/table :is\(a\[href\], button, summary, \[role="checkbox"\]\):focus-visible \{\s*outline: 3px solid var\(--ring\);\s*outline-offset: -3px;\s*box-shadow: none;\s*\}/)
  })

  it('gives every button size the control target height, and icon buttons its width too', () => {
    expect(buttonVariants({ size: 'default' })).toContain('min-h-control')
    expect(buttonVariants({ size: 'sm' })).toContain('min-h-control')
    expect(buttonVariants({ size: 'lg' })).toContain('min-h-control')
    const icon = buttonVariants({ size: 'icon' })
    expect(icon).toContain('min-h-control')
    expect(icon).toContain('min-w-control')
  })

  it('gives form controls and row links the control target height', () => {
    expect(controlClass).toContain('min-h-control')
    expect(rowLinkClass).toContain('min-h-control')
    expect(disclosureTriggerClass).toContain('min-h-control')
  })

  it('gives select triggers, select items and tabs the control target height', () => {
    expect(sourceFile('src/components/ui/select.tsx')).toContain('min-h-control')
    expect(sourceFile('src/components/ui/tabs.tsx')).toContain('min-h-control')
  })

  it('gives checkbox and radio field labels the control target height', () => {
    const check = render(createElement(CheckField, { label: 'Seç' }))
    expect(check.container.querySelector('label')?.className).toContain('min-h-control')
    check.unmount()
    const radio = render(createElement(RadioField, { label: 'Seç', name: 'r' }))
    expect(radio.container.querySelector('label')?.className).toContain('min-h-control')
  })
})
