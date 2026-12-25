import '@testing-library/jest-dom/vitest'
import { cleanup, configure } from '@testing-library/react'
import { afterEach, beforeEach } from 'vitest'
import { loadLanguage, syncLanguagePreference } from '@/lib/i18n/runtime'
import { resetFocusOnNavigation } from '@/hooks/use-focus-on-navigation'

configure({ asyncUtilTimeout: 5_000 })
await Promise.all([loadLanguage('tr'), loadLanguage('en')])

const defaultMatchMedia = (query: string) => ({
  matches: query.includes('min-width'),
  media: query,
  onchange: null,
  addEventListener: () => {},
  removeEventListener: () => {},
  addListener: () => {},
  removeListener: () => {},
  dispatchEvent: () => false,
}) as unknown as MediaQueryList

window.matchMedia = defaultMatchMedia

beforeEach(() => {
  window.matchMedia = defaultMatchMedia
  localStorage.removeItem('bp_language')
  syncLanguagePreference()
})
afterEach(() => {
  cleanup()
  resetFocusOnNavigation()
  sessionStorage.clear()
})
