import { act, fireEvent, screen, waitFor } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { axeViolations } from '@/test/axe'

vi.mock('@/features/feature-flags/feature-flags', () => ({ loadFeatureFlags: () => Promise.resolve() }))

function languageFile(language: 'tr' | 'en') {
  const file = Promise.withResolvers<void>()
  vi.doMock(`virtual:i18n/${language}`, async () => {
    await file.promise
    return vi.importActual(`virtual:i18n/${language}`)
  })
  return file
}

function mountProbeApp() {
  vi.doMock('@/App.tsx', async () => {
    const { tx, useLanguage } = await import('@/lib/i18n')
    const { LanguageSwitcher } = await import('@/components/layout/language-switcher')
    return { default: function Probe() {
      useLanguage()
      return <>
        <h1>{tx('Giriş yap')}</h1>
        <input aria-label="name" />
        <LanguageSwitcher />
      </>
    } }
  })
  vi.doMock('@/lib/providers', async () => {
    const { LanguageProvider } = await import('@/lib/i18n')
    return { Providers: LanguageProvider }
  })
}

async function start(saved: 'tr' | 'en') {
  localStorage.setItem('bp_language', saved)
  document.body.innerHTML = '<div id="root"></div>'
  mountProbeApp()
  await act(() => import('@/main'))
}

describe('loading the texts of a language', () => {
  beforeEach(() => {
    vi.resetModules()
    vi.doUnmock('virtual:i18n/tr')
    vi.doUnmock('virtual:i18n/en')
  })

  it('renders nothing until the saved language has arrived, then renders it', async () => {
    const english = languageFile('en')
    await start('en')
    expect(document.getElementById('root')).toBeEmptyDOMElement()
    english.resolve()
    expect(await screen.findByRole('heading')).toHaveTextContent('Sign in')
  })

  it('keeps the old language on a switch until the other one has arrived', async () => {
    const english = languageFile('en')
    await start('tr')
    fireEvent.click(await screen.findByRole('button', { name: /TR \/ EN/ }))
    expect(screen.getByRole('heading')).toHaveTextContent('Giriş yap')
    expect(document.documentElement.lang).not.toBe('en')
    english.resolve()
    await waitFor(() => expect(screen.getByRole('heading')).toHaveTextContent('Sign in'))
    expect(localStorage.getItem('bp_language')).toBe('en')
  })

  it('shows a message with a retry in both languages when the first file fails', async () => {
    const english = languageFile('en')
    await start('en')
    english.reject(new TypeError('Failed to fetch dynamically imported module'))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Dil dosyası yüklenemedi.')
    expect(alert).toHaveTextContent('The language file could not be loaded.')
    expect(screen.getByRole('button', { name: 'Yeniden dene / Retry' })).toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('keeps the page and what was typed when the file of a switch fails, and tries again on the next click', async () => {
    let attempts = 0
    const first = Promise.withResolvers<void>()
    vi.doMock('virtual:i18n/en', async () => {
      if (++attempts === 1) await first.promise
      return vi.importActual('virtual:i18n/en')
    })
    await start('tr')
    fireEvent.change(await screen.findByRole('textbox'), { target: { value: 'half filled' } })
    fireEvent.click(screen.getByRole('button', { name: /TR \/ EN/ }))
    first.reject(new TypeError('Failed to fetch dynamically imported module'))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Dil değiştirilemedi. Sayfayı yenileyip yeniden deneyin.')
    expect(alert).toHaveTextContent('The language could not be changed. Reload the page and try again.')
    expect(screen.getByRole('textbox')).toHaveValue('half filled')
    expect(screen.getByRole('heading')).toHaveTextContent('Giriş yap')
    expect(localStorage.getItem('bp_language')).toBe('tr')
    expect(await axeViolations(document.body)).toEqual([])
    fireEvent.click(screen.getByRole('button', { name: /TR \/ EN/ }))
    await waitFor(() => expect(screen.getByRole('heading')).toHaveTextContent('Sign in'))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(screen.getByRole('textbox')).toHaveValue('half filled')
  })
})
