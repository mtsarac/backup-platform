import { fireEvent, screen } from '@testing-library/react'
import { render } from '@/test/render'
import { MemoryRouter } from 'react-router-dom'
import axe from 'axe-core'
import { beforeEach, describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { PrivacyPage } from './privacy-page'

const show = () => render(<MemoryRouter><PrivacyPage /></MemoryRouter>)
describe('Privacy page', () => {
  beforeEach(() => changeLanguage('tr'))

  it('renders the sample policy in Turkish', () => {
    show()
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1)
    expect(screen.getByRole('heading', { name: 'Gizlilik politikası' })).toBeInTheDocument()
    expect(screen.getByText(/Örnek metin/)).toBeInTheDocument()
    expect(screen.getByText(/gözden geçirilip düzeltilecektir/)).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Veri sorumlusu' })).toBeInTheDocument()
    expect(screen.getByText(/Demo talepleri, silininceye kadar saklanır/)).toBeInTheDocument()
    expect(screen.getByText(/30 gün sonra kaldırılır/)).toBeInTheDocument()
    expect(screen.getByText(/kiracının belirlediği saklama süresine/)).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Haklarınız' })).toBeInTheDocument()
    expect(screen.getByText(/erişme/)).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'İletişim' })).toBeInTheDocument()
  })

  it('switches to English', () => {
    show()
    fireEvent.click(screen.getByRole('button', { name: 'TR / EN: Dili değiştir' }))
    expect(screen.getByRole('heading', { name: 'Privacy policy' })).toBeInTheDocument()
    expect(screen.getByText(/Sample text/)).toBeInTheDocument()
    expect(screen.getByText(/removed after 30 days/)).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Your rights' })).toBeInTheDocument()
  })

  it.each(['tr', 'en'] as const)('has no accessibility violations in %s', async (language) => {
    changeLanguage(language)
    const { container } = show()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations.map(v => v.id)).toEqual([])
  })
})
