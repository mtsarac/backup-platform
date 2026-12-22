import { useState } from 'react'
import { describe, expect, it, vi } from 'vitest'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { SearchablePicker, type PickerOption } from './searchable-picker'

const options: PickerOption[] = [
  { value: 'a', label: 'Muhasebe', description: 'Gece yedeği' },
  { value: 'b', label: 'Satış', description: 'Haftalık' },
  { value: 'c', label: 'İstanbul şubesi' },
]

function Harness({ initial = '', items = options }: { initial?: string; items?: PickerOption[] }) {
  const [value, setValue] = useState(initial)
  return <>
    <SearchablePicker label="Yedek dosyası" placeholder="Tüm yedekler" options={items} value={value} onChange={setValue} />
    <output aria-label="seçili">{value}</output>
  </>
}
const shown = () => screen.queryAllByRole('option').map((option) => option.textContent)

describe('SearchablePicker', () => {
  it('lists every choice when opened and narrows them as the user types a name', async () => {
    render(<Harness />)
    await userEvent.click(screen.getByRole('combobox', { name: 'Yedek dosyası' }))
    expect(shown()).toHaveLength(3)
    await userEvent.keyboard('mu')
    expect(shown()).toEqual(['MuhasebeGece yedeği'])
  })

  it('finds a name regardless of Turkish letter case', async () => {
    render(<Harness />)
    await userEvent.type(screen.getByRole('combobox', { name: 'Yedek dosyası' }), 'istanbul')
    expect(shown()).toEqual(['İstanbul şubesi'])
  })

  it('also searches the secondary line', async () => {
    render(<Harness />)
    await userEvent.type(screen.getByRole('combobox', { name: 'Yedek dosyası' }), 'haftalık')
    expect(shown()).toEqual(['SatışHaftalık'])
  })

  it('picks a choice with the mouse and shows its name in the box', async () => {
    render(<Harness />)
    await userEvent.click(screen.getByRole('combobox', { name: 'Yedek dosyası' }))
    await userEvent.click(await screen.findByRole('option', { name: /Satış/ }))
    expect(screen.getByLabelText('seçili')).toHaveTextContent('b')
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveValue('Satış')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
  })

  it('works from the keyboard: arrows move, Enter picks, Escape closes', async () => {
    render(<Harness />)
    screen.getByRole('combobox', { name: 'Yedek dosyası' }).focus()
    await userEvent.keyboard('{ArrowDown}{ArrowDown}{Enter}')
    expect(screen.getByLabelText('seçili')).toHaveTextContent('b')
    await userEvent.keyboard('{ArrowDown}')
    expect(screen.getByRole('listbox')).toBeInTheDocument()
    await userEvent.keyboard('{Escape}')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
  })

  it('says so when nothing matches and picks nothing on Enter', async () => {
    render(<Harness />)
    await userEvent.type(screen.getByRole('combobox', { name: 'Yedek dosyası' }), 'zzz{Enter}')
    expect(screen.getByText('Eşleşen sonuç yok')).toHaveAttribute('role', 'status')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveAttribute('aria-expanded', 'false')
    expect(screen.getByLabelText('seçili')).toHaveTextContent('')
  })

  it('scrolls the option the arrow keys moved to into view and names the list by the field label', async () => {
    const scrollIntoView = vi.fn()
    Element.prototype.scrollIntoView = scrollIntoView
    render(<Harness />)
    screen.getByRole('combobox', { name: 'Yedek dosyası' }).focus()
    await userEvent.keyboard('{ArrowDown}{ArrowDown}')
    expect(scrollIntoView).toHaveBeenLastCalledWith({ block: 'nearest' })
    expect(scrollIntoView.mock.contexts.at(-1)).toBe(screen.getByRole('option', { name: /Satış/ }))
    expect(screen.getByRole('listbox')).toHaveAccessibleName('Yedek dosyası')
    Reflect.deleteProperty(Element.prototype, 'scrollIntoView')
  })

  it('shows the current choice and lets the user clear it', async () => {
    render(<Harness initial="a" />)
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveValue('Muhasebe')
    await userEvent.click(screen.getByRole('button', { name: 'Seçimi temizle' }))
    expect(screen.getByLabelText('seçili')).toHaveTextContent('')
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveValue('')
  })

  it('offers no clear button when nothing is chosen', () => {
    render(<Harness />)
    expect(screen.queryByRole('button', { name: 'Seçimi temizle' })).not.toBeInTheDocument()
  })

  it('names a current choice that is not among the loaded options', () => {
    render(<SearchablePicker label="Yedek dosyası" options={options} value="old" selectedLabel="Eski yedek" onChange={() => undefined} />)
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveValue('Eski yedek')
  })

  it('renders the list in a portaled popover outside the picker subtree, with its own scroll container', async () => {
    const { container } = render(<div id="picker-host"><Harness /></div>)
    await userEvent.click(screen.getByRole('combobox', { name: 'Yedek dosyası' }))
    const listbox = await screen.findByRole('listbox')
    expect(document.getElementById('picker-host')!.contains(listbox)).toBe(false)
    expect(container.contains(listbox)).toBe(false)
    const scroller = listbox.parentElement!
    expect(scroller).toHaveClass('max-h-64')
    expect(scroller).toHaveClass('overflow-y-auto')
    expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toHaveFocus()
  })

  it('closes on an outside click and on Escape, returning focus to the input', async () => {
    render(<><Harness /><button type="button">dışarısı</button></>)
    const input = screen.getByRole('combobox', { name: 'Yedek dosyası' })
    await userEvent.click(input)
    expect(await screen.findByRole('listbox')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'dışarısı' }))
    await waitFor(() => expect(screen.queryByRole('listbox')).not.toBeInTheDocument())
    await userEvent.click(input)
    expect(await screen.findByRole('listbox')).toBeInTheDocument()
    await userEvent.keyboard('{Escape}')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
    expect(input).toHaveFocus()
  })

  it('stops offering choices when access is disabled while the list is open', async () => {
    const props = { label: 'Yedek dosyası', options, value: '', onChange: () => undefined }
    const { rerender } = render(<SearchablePicker {...props} />)
    await userEvent.click(screen.getByRole('combobox'))
    expect(shown()).toHaveLength(3)
    rerender(<SearchablePicker {...props} disabled />)
    expect(screen.getByRole('combobox')).toBeDisabled()
    expect(screen.getByRole('combobox')).toHaveAttribute('aria-expanded', 'false')
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument()
  })
})
