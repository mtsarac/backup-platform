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
    return { default: function Probe() {
      const { language, setLanguage } = useLanguage()
      return <button onClick={() => setLanguage(language === 'tr' ? 'en' : 'tr')}>{tx('Giriş yap')}</button>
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
    expect(await screen.findByRole('button')).toHaveTextContent('Sign in')
  })

  it('keeps the old language on a switch until the other one has arrived', async () => {
    const english = languageFile('en')
    await start('tr')
    fireEvent.click(await screen.findByRole('button', { name: 'Giriş yap' }))
    expect(screen.getByRole('button')).toHaveTextContent('Giriş yap')
    expect(document.documentElement.lang).not.toBe('en')
    english.resolve()
    await waitFor(() => expect(screen.getByRole('button')).toHaveTextContent('Sign in'))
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

  it('shows the same message when the file of a switch fails', async () => {
    const english = languageFile('en')
    await start('tr')
    fireEvent.click(await screen.findByRole('button', { name: 'Giriş yap' }))
    english.reject(new TypeError('Failed to fetch dynamically imported module'))
    expect(await screen.findByRole('alert')).toHaveTextContent('The language file could not be loaded.')
  })
})
