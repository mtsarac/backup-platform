import '@testing-library/jest-dom/vitest'
import { cleanup, configure } from '@testing-library/react'
import { afterEach, beforeEach, vi } from 'vitest'
import { syncLanguagePreference } from '@/lib/i18n/runtime'
import { resetFocusOnNavigation } from '@/hooks/use-focus-on-navigation'

// The 1s findBy/waitFor default is shorter than a refetch under CPU contention; passing assertions still return immediately.
configure({ asyncUtilTimeout: 5_000 })

beforeEach(() => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: query.includes('min-width'), addEventListener: () => {}, removeEventListener: () => {} }))
  localStorage.removeItem('bp_language')
  syncLanguagePreference()
})
afterEach(() => {
  cleanup()
  resetFocusOnNavigation()
  sessionStorage.clear()
  Reflect.deleteProperty(window, 'matchMedia')
})
