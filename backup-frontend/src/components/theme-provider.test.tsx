import { act, fireEvent, render, screen } from '@testing-library/react/pure'
import { useContext } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ThemeProvider } from './theme-provider'
import { ThemeContext } from './theme-context'

function systemPreference(initial: boolean) {
  let matches = initial
  const listeners = new Set<(event: MediaQueryListEvent) => void>()
  const media = {
    get matches() { return matches },
    addEventListener: (_type: string, listener: (event: MediaQueryListEvent) => void) => listeners.add(listener),
    removeEventListener: (_type: string, listener: (event: MediaQueryListEvent) => void) => listeners.delete(listener),
  }
  vi.stubGlobal('matchMedia', () => media)
  return (value: boolean) => {
    matches = value
    act(() => listeners.forEach(listener => listener({ matches } as MediaQueryListEvent)))
  }
}

describe('theme preference', () => {
  beforeEach(() => {
    localStorage.clear()
    document.documentElement.className = ''
  })
  afterEach(() => vi.unstubAllGlobals())

  it.each([false, true])('defaults to the system preference (dark: %s)', dark => {
    systemPreference(dark)
    render(<ThemeProvider><div>Content</div></ThemeProvider>)
    expect(document.documentElement.classList.contains('dark')).toBe(dark)
  })

  it('follows system preference changes', () => {
    const setSystemDark = systemPreference(false)
    render(<ThemeProvider><div>Content</div></ThemeProvider>)
    setSystemDark(true)
    expect(document.documentElement).toHaveClass('dark')
    setSystemDark(false)
    expect(document.documentElement).not.toHaveClass('dark')
  })

  it.each(['light', 'dark'])('honors a saved %s preference over system changes', theme => {
    localStorage.setItem('backup-theme', theme)
    const setSystemDark = systemPreference(theme === 'light')
    render(<ThemeProvider><div>Content</div></ThemeProvider>)
    expect(document.documentElement.classList.contains('dark')).toBe(theme === 'dark')
    setSystemDark(theme !== 'light')
    expect(document.documentElement.classList.contains('dark')).toBe(theme === 'dark')
  })

  it('falls back to system when the stored value is not a theme', () => {
    localStorage.setItem('backup-theme', 'neon')
    systemPreference(true)
    render(<ThemeProvider><div>Content</div></ThemeProvider>)
    expect(document.documentElement).toHaveClass('dark')
  })

  it('falls back to system when reading storage throws', () => {
    systemPreference(false)
    vi.spyOn(localStorage, 'getItem').mockImplementation(() => { throw new Error('blocked') })
    render(<ThemeProvider><div>Content</div></ThemeProvider>)
    expect(document.documentElement).not.toHaveClass('dark')
  })

  it('still applies the chosen theme when writing storage throws', () => {
    systemPreference(false)
    render(<ThemeProvider><ThemeProbe /></ThemeProvider>)
    vi.spyOn(localStorage, 'setItem').mockImplementation(() => { throw new Error('blocked') })
    fireEvent.click(screen.getByRole('button', { name: 'to-dark' }))
    expect(document.documentElement).toHaveClass('dark')
  })
})

function ThemeProbe() {
  const theme = useContext(ThemeContext)
  return <button type="button" onClick={() => theme?.setTheme('dark')}>to-dark</button>
}
