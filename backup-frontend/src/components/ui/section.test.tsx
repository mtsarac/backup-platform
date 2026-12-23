import { render, screen, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { Fact, Facts, Section } from './section'

describe('Fact', () => {
  it('keeps the hint inside the dd so the dl only holds dt and dd children', () => {
    render(<Facts><Fact label="Durum" hint="Son deneme">Başarılı</Fact></Facts>)
    const hint = screen.getByText('Son deneme')
    expect(hint.parentElement?.tagName).toBe('DD')
    expect(hint.closest('div')?.children).toHaveLength(2)
  })
})

describe('Section', () => {
  it('renders one labelled section with the title, description and action in its header', () => {
    render(<Section title="Depolama" description="Kullanılan alan" actions={<button>Yenile</button>}><p>içerik</p></Section>)
    const region = screen.getByRole('region', { name: 'Depolama' })
    expect(within(region).getByRole('heading', { level: 2, name: 'Depolama' })).toBeInTheDocument()
    expect(within(region).getByText('Kullanılan alan')).toBeInTheDocument()
    expect(within(region).getByRole('button', { name: 'Yenile' })).toBeInTheDocument()
    expect(within(region).getByText('içerik')).toBeInTheDocument()
  })

  it('draws a card only when asked, and never around a table section', () => {
    render(<>
      <Section title="Plain">a</Section>
      <Section title="Boxed" card>b</Section>
      <Section title="Listed" card flush>c</Section>
    </>)
    const card = (name: string) => screen.getByRole('region', { name }).getAttribute('data-slot')
    expect(card('Plain')).toBeNull()
    expect(card('Boxed')).toBe('card')
    expect(card('Listed')).toBeNull()
  })

  it('frames the table of a page that has not moved to cards, and leaves a moved table section to the table', () => {
    render(<>
      <Section title="Old" flush>a</Section>
      <Section title="New" card flush>b</Section>
    </>)
    const framed = (name: string) => screen.getByRole('region', { name }).querySelector('[data-slot=table-frame]') !== null
    expect(framed('Old')).toBe(true)
    expect(framed('New')).toBe(false)
  })

  it('marks a danger zone with and without the card', () => {
    render(<>
      <Section title="Sil" tone="danger">x</Section>
      <Section title="Hesabı sil" card tone="danger">y</Section>
      <Section title="Profil" card>z</Section>
    </>)
    const tone = (name: string) => screen.getByRole('region', { name }).getAttribute('data-tone')
    expect(tone('Sil')).toBe('danger')
    expect(tone('Hesabı sil')).toBe('danger')
    expect(tone('Profil')).toBeNull()
  })
})
