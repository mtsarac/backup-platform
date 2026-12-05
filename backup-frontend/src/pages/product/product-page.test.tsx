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

  it('shows features, three steps and five package cards in Turkish', () => {
    show()
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1)
    const features = screen.getByRole('region', { name: 'Özellikler' })
    expect(within(features).getAllByRole('listitem')).toHaveLength(6)
    expect(within(features).getByText('Şifreli yedekler')).toBeInTheDocument()
    expect(within(screen.getByRole('region', { name: 'Nasıl çalışır' })).getAllByRole('listitem')).toHaveLength(3)
    const packages = within(screen.getByRole('region', { name: 'Paketler' })).getAllByRole('listitem')
    expect(packages.map(item => within(item).getByRole('heading').textContent)).toEqual(['1 GB', '2 GB', '5 GB', '20 GB', '50 GB'])
    expect(screen.getByText('Kota, tüm hedefler toplamında sayılır.')).toBeInTheDocument()
    expect(screen.queryByText(/₺|\$|€/)).not.toBeInTheDocument()
  })

  it('ends with a footer carrying the product name', () => {
    show()
    expect(within(screen.getByRole('contentinfo')).getByText('backup-platform')).toBeInTheDocument()
  })

  it('offers sign in and request demo in the top banner', () => {
    show()
    const banner = screen.getByRole('navigation', { name: 'Ana gezinme' })
    expect(within(banner).getByRole('link', { name: 'Giriş yap' })).toHaveAttribute('href', '/login')
    expect(within(banner).getByRole('link', { name: 'Demo talep et' })).toHaveAttribute('href', '#demo')
    const hero = screen.getByRole('main').querySelector('header')!
    expect(within(hero).getByRole('link', { name: 'Giriş yap' })).toHaveAttribute('href', '/login')
    expect(within(hero).getByRole('link', { name: 'Demo talep et' })).toHaveAttribute('href', '#demo')
    expect(document.getElementById('demo')).toContainElement(screen.getByText('Ürünü denemek için demo talep edebilirsiniz.'))
  })

  it('switches to English', () => {
    show()
    fireEvent.click(screen.getByRole('button', { name: 'TR / EN: Dili değiştir' }))
    const banner = screen.getByRole('navigation', { name: 'Main navigation' })
    expect(within(banner).getByRole('link', { name: 'Sign in' })).toBeInTheDocument()
    expect(within(banner).getByRole('link', { name: 'Request a demo' })).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Packages' })).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'Features' })).toBeInTheDocument()
    expect(screen.getByRole('region', { name: 'How it works' })).toBeInTheDocument()
    expect(within(screen.getByRole('contentinfo')).getByText('backup-platform')).toBeInTheDocument()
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
