import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { render } from '@/test/render'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { CheckField } from '@/components/ui/check-field'
import { RadioField } from '@/components/ui/radio-field'
import { Disclosure } from '@/components/ui/disclosure'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { FilterField, FilterSelect } from '@/components/ui/filters'
import { Field } from '@/components/ui/field'
import { Select as NativeSelect } from '@/components/ui/text-input'
import { Tabs } from '@/components/ui/tabs'

function cursorRules(): string {
  const path = ['src/index.css', 'backup-frontend/src/index.css'].map(p => resolve(p)).find(p => existsSync(p))!
  const css = readFileSync(path, 'utf8')
  const rules: string[] = []
  for (const match of css.matchAll(/([^{}]+)\{\s*cursor:\s*(pointer|not-allowed);?\s*\}/g)) {
    rules.push(`${match[1]!.trim()}{cursor:${match[2]!}}`)
  }
  return rules.join('\n')
}

function injectCursorRules() {
  const style = document.createElement('style')
  style.textContent = cursorRules()
  document.head.append(style)
  return style
}

describe('clickable cursor', () => {
  it('gives a pointer to button, link button, menu item, tab, checkbox and select trigger, and not-allowed when disabled', () => {
    const style = injectCursorRules()
    try {
      render(<>
        <Button>Kaydet</Button>
        <Button disabled>Kaydedilemez</Button>
        <a className={buttonVariants()} href="/tenants/1">Bağlantı düğmesi</a>
        <Tabs idPrefix="c" label="Bölümler" value="a" onChange={() => {}} items={[
          { value: 'a', label: 'Bir' },
          { value: 'b', label: 'İki', disabled: true },
        ]} />
        <CheckField label="Onayla" />
        <CheckField label="Onaylayamaz" disabled />
        <RadioField label="Seçenek" name="secenek" />
        <Disclosure title="Ayrıntı">İçerik</Disclosure>
        <DropdownMenu defaultOpen>
          <DropdownMenuTrigger>Aç</DropdownMenuTrigger>
          <DropdownMenuContent>
            <DropdownMenuItem>Düzenle</DropdownMenuItem>
            <DropdownMenuItem disabled>Silinemez</DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
        <Select defaultValue="x" defaultOpen>
          <SelectTrigger aria-label="Seçici"><SelectValue /></SelectTrigger>
          <SelectContent>
            <SelectItem value="x">Bir</SelectItem>
          </SelectContent>
        </Select>
        <Select defaultValue="y" disabled>
          <SelectTrigger aria-label="Devre dışı seçici"><SelectValue /></SelectTrigger>
        </Select>
      </>)
      render(<>
        <FilterSelect label="Durum" value="a" onChange={() => {}} options={{ a: 'Bir', b: 'İki' }} />
        <FilterField label="Sarmal seçim"><Select disabled><SelectTrigger><SelectValue /></SelectTrigger></Select></FilterField>
      </>)
      render(<>
        <Field label="Yerel seçim">{control => <NativeSelect {...control}><option value="a">Bir</option></NativeSelect>}</Field>
        <Field label="Devre dışı yerel seçim">{control => <NativeSelect {...control} disabled><option value="a">Bir</option></NativeSelect>}</Field>
        <FilterField label="Sarmal yerel seçim"><NativeSelect disabled><option value="a">Bir</option></NativeSelect></FilterField>
      </>)

      const cursorOf = (element: Element) => getComputedStyle(element).cursor
      const button = screen.getByRole('button', { name: 'Kaydet' })
      const linkButton = screen.getByRole('link', { name: 'Bağlantı düğmesi' })
      const tab = screen.getByRole('tab', { name: 'Bir' })
      const checkbox = screen.getByRole('checkbox', { name: 'Onayla' })
      const menuItem = screen.getByRole('menuitem', { name: 'Düzenle' })
      const selectTrigger = screen.getByRole('combobox', { name: 'Seçici' })
      {
        expect(cursorOf(button), 'button').toBe('pointer')
        expect(cursorOf(linkButton), 'link button').toBe('pointer')
        expect(cursorOf(tab), 'tab').toBe('pointer')
        expect(cursorOf(checkbox), 'checkbox').toBe('pointer')
        expect(cursorOf(checkbox.closest('label')!), 'checkbox label').toBe('pointer')
        expect(cursorOf(screen.getByRole('radio', { name: 'Seçenek' })), 'radio').toBe('pointer')
        expect(cursorOf(screen.getByText('Ayrıntı')), 'summary').toBe('pointer')
        expect(cursorOf(menuItem), 'menu item').toBe('pointer')
        expect(cursorOf(selectTrigger), 'select trigger').toBe('pointer')
        expect(menuItem.className).not.toContain('cursor-default')
        const options = screen.queryAllByRole('option').filter(option => option.hasAttribute('data-slot'))
        expect(options.length).toBeGreaterThan(0)
        for (const option of options) {
          expect(cursorOf(option), 'option').toBe('pointer')
          expect(option.className).not.toContain('cursor-default')
        }
      }

      expect(cursorOf(screen.getByRole('button', { name: 'Kaydedilemez' })), 'disabled button').toBe('not-allowed')
      expect(cursorOf(screen.getByRole('tab', { name: 'İki' })), 'disabled tab').toBe('not-allowed')
      expect(cursorOf(screen.getByRole('checkbox', { name: 'Onaylayamaz' })), 'disabled checkbox').toBe('not-allowed')
      expect(cursorOf(screen.getByRole('menuitem', { name: 'Silinemez' })), 'disabled menu item').toBe('not-allowed')
      expect(cursorOf(screen.getByRole('combobox', { name: 'Devre dışı seçici' })), 'disabled select trigger').toBe('not-allowed')
      expect(cursorOf(screen.getByText('Durum')), 'select field label').toBe('pointer')
      expect(cursorOf(screen.getByText('Sarmal seçim')), 'disabled select label').toBe('not-allowed')
      expect(cursorOf(screen.getByText('Yerel seçim')), 'native select field label').toBe('pointer')
      expect(cursorOf(screen.getByText('Devre dışı yerel seçim')), 'disabled native select field label').toBe('not-allowed')
      expect(cursorOf(screen.getByText('Sarmal yerel seçim')), 'disabled wrapping native select label').toBe('not-allowed')
    } finally {
      style.remove()
    }
  })
})
