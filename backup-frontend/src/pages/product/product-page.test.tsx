import { describe, expect, it, beforeEach } from 'vitest'
import { fireEvent, screen, within } from '@testing-library/react'
import { render } from '@/test/render'
import { MemoryRouter } from 'react-router-dom'
import axe from 'axe-core'
import { changeLanguage } from '@/lib/i18n/runtime'
import { ProductPage } from './product-page'

const show = () => render(<MemoryRouter><ProductPage /></MemoryRouter>)

describe('Product page', () => {
  beforeEach(() => changeLanguage('tr'))

  it('introduces the product in Turkish with one h1 and the five plans', () => {
    show()
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1)
    const plans = screen.getByRole('region', { name: 'Planlar' })
    const items = within(plans).getAllByRole('listitem').map(item => item.textContent)
    expect(items).toEqual(['1 GB', '2 GB', '5 GB', '20 GB', '50 GB'])
  })

  it('offers sign in and request demo in the top banner', () => {
    show()
    const banner = screen.getByRole('navigation', { name: 'Ana gezinme' })
    expect(within(banner).getByRole('link', { name: 'Giriş yap' })).toHaveAttribute('href', '/login')
    expect(within(banner).getByRole('link', { name: 'Demo talep et' })).toHaveAttribute('href', '#demo')
    expect(document.getElementById('demo')).toContainElement(screen.getByText('Ürünü denemek için demo talep edebilirsiniz.'))
  })

  it('switches to English', () => {
    show()
    fireEvent.click(screen.getByRole('button', { name: 'TR / EN: Dili değiştir' }))
    const banner = screen.getByRole('navigation', { name: 'Main navigation' })
    expect(within(banner).getByRole('link', { name: 'Sign in' })).toBeInTheDocument()
    expect(within(banner).getByRole('link', { name: 'Request a demo' })).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Plans' })).toBeInTheDocument()
    expect(screen.getByText('You can request a demo to try the product.')).toBeInTheDocument()
    expect(document.documentElement.lang).toBe('en')
  })

  it.each(['tr', 'en'] as const)('has no accessibility violations in %s', async (language) => {
    changeLanguage(language)
    const { container } = show()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations.map(v => v.id)).toEqual([])
  })
})
