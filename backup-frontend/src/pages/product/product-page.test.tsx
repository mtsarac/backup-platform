import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it, beforeEach, vi } from 'vitest'
import { fireEvent, screen, within } from '@testing-library/react'
import { render } from '@/test/render'
import { MemoryRouter } from 'react-router-dom'
import axe from 'axe-core'
import { changeLanguage } from '@/lib/i18n/runtime'
import { ProductPage } from './product-page'

vi.mock('@/lib/api/client', async importOriginal => ({ ...await importOriginal<typeof import('@/lib/api/client')>(), apiRequest: vi.fn() }))
import { ApiError, apiRequest } from '@/lib/api/client'

const show = () => render(<MemoryRouter><ProductPage /></MemoryRouter>)

describe('Product page', () => {
  beforeEach(() => changeLanguage('tr'))
  beforeEach(() => vi.resetAllMocks())

  it('shows features, three steps and five package cards in Turkish', () => {
    show()
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1)
    const features = screen.getByRole('region', { name: 'Özellikler' })
    expect(within(features).getAllByRole('listitem')).toHaveLength(6)
    expect(within(features).getByText('Şifreli yedekler')).toBeInTheDocument()
    expect(within(features).getByText('Yedekler varsayılan olarak şifrelenir.')).toBeInTheDocument()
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
  it('links to the privacy policy from the footer and near the demo form', () => {
    show()
    expect(within(screen.getByRole('contentinfo')).getByRole('link', { name: 'Gizlilik politikası' })).toHaveAttribute('href', '/privacy')
    expect(within(document.getElementById('demo')!).getByRole('link', { name: 'Gizlilik politikası' })).toHaveAttribute('href', '/privacy')
  })

  it('offers sign in and request demo in the top banner', () => {
    show()
    const banner = screen.getByRole('navigation', { name: 'Ana gezinme' })
    expect(within(banner).getByRole('button', { name: /^Tema: Sistem/ })).toBeInTheDocument()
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

  it('submits the demo request and shows success', async () => {
    vi.mocked(apiRequest).mockResolvedValueOnce(undefined)
    show()
    fireEvent.change(screen.getByLabelText('Ad'), { target: { value: 'Ada' } })
    fireEvent.change(screen.getByLabelText('Şirket'), { target: { value: 'Acme' } })
    fireEvent.change(screen.getByLabelText('E-posta'), { target: { value: 'ada@example.com' } })
    fireEvent.change(screen.getByLabelText('Mesaj'), { target: { value: 'Demo please' } })
    fireEvent.click(screen.getByRole('button', { name: 'Demo talebini gönder' }))
    expect(await screen.findByRole('status')).toHaveTextContent('Demo talebiniz gönderildi.')
    expect(apiRequest).toHaveBeenCalledWith('demo-requests', { method: 'POST', json: { name: 'Ada', company: 'Acme', email: 'ada@example.com', message: 'Demo please' } })
  })

  it('shows an error and preserves the entered data when submission fails', async () => {
    vi.mocked(apiRequest).mockRejectedValueOnce(new Error('failed'))
    show()
    fireEvent.change(screen.getByLabelText('Ad'), { target: { value: 'Ada' } })
    fireEvent.change(screen.getByLabelText('Şirket'), { target: { value: 'Acme' } })
    fireEvent.change(screen.getByLabelText('E-posta'), { target: { value: 'ada@example.com' } })
    fireEvent.change(screen.getByLabelText('Mesaj'), { target: { value: 'Demo please' } })
    fireEvent.click(screen.getByRole('button', { name: 'Demo talebini gönder' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Demo talebi gönderilemedi. Lütfen tekrar deneyin.')
    expect(screen.getByRole('button', { name: 'Yeniden dene' })).toBeInTheDocument()
    expect(screen.getByLabelText('Mesaj')).toHaveValue('Demo please')
  })

  it('binds a backend field error to its control', async () => {
    vi.mocked(apiRequest).mockRejectedValueOnce(new ApiError(400, { error: 'invalid_request', field: 'email', code: 'invalid_value' }))
    show()
    fireEvent.change(screen.getByLabelText('Ad'), { target: { value: 'Ada' } })
    fireEvent.change(screen.getByLabelText('Şirket'), { target: { value: 'Acme' } })
    fireEvent.change(screen.getByLabelText('E-posta'), { target: { value: 'bad@x' } })
    fireEvent.change(screen.getByLabelText('Mesaj'), { target: { value: 'Hi' } })
    fireEvent.click(screen.getByRole('button', { name: 'Demo talebini gönder' }))
    const input = screen.getByLabelText('E-posta')
    expect(await screen.findByText('Girilen değer geçersiz.')).toHaveAttribute('role', 'alert')
    expect(input).toHaveAttribute('aria-invalid', 'true')
    expect(input.getAttribute('aria-describedby')).toBe(screen.getByText('Girilen değer geçersiz.').id)
    expect(input).toHaveFocus()
    expect(screen.getByLabelText('Ad')).not.toHaveAttribute('aria-invalid')
  })

  it.each(['tr', 'en'] as const)('has no accessibility violations in %s', async (language) => {
    changeLanguage(language)
    const { container } = show()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations.map(v => v.id)).toEqual([])
  })
  it('ships a meta description in the document shell', () => {
    const path = ['index.html', 'backup-frontend/index.html'].map(p => resolve(p)).find(p => existsSync(p))!
    const html = readFileSync(path, 'utf8')
    const description = html.match(/name="description" content="([^"]+)"/)?.[1] ?? ''
    expect(description.length).toBeGreaterThan(20)
  })
})
