import axe from 'axe-core'
import userEvent from '@testing-library/user-event'
import { screen } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import { render } from '@/test/render'
import { changeLanguage } from '@/lib/i18n/runtime'
import { ThemeToggle } from './theme-toggle'

describe('Theme toggle', () => {
  beforeEach(() => {
    localStorage.clear()
    document.documentElement.className = ''
    changeLanguage('tr')
  })

  it('is a single button that cycles system, light, dark, system and keeps the choice', async () => {
    render(<ThemeToggle />)
    expect(screen.getAllByRole('button')).toHaveLength(1)
    const user = userEvent.setup()
    expect(screen.getByRole('button', { name: 'Tema: Sistem. Açık temaya geç' })).toHaveAttribute('title', 'Tema: Sistem. Açık temaya geç')
    await user.click(screen.getByRole('button'))
    expect(localStorage.getItem('backup-theme')).toBe('light')
    expect(document.documentElement).not.toHaveClass('dark')
    expect(screen.getByRole('button', { name: 'Tema: Açık. Koyu temaya geç' })).toHaveAttribute('title', 'Tema: Açık. Koyu temaya geç')
    await user.click(screen.getByRole('button'))
    expect(localStorage.getItem('backup-theme')).toBe('dark')
    expect(document.documentElement).toHaveClass('dark')
    expect(screen.getByRole('button', { name: 'Tema: Koyu. Sistem temasına geç' })).toBeInTheDocument()
    await user.click(screen.getByRole('button'))
    expect(localStorage.getItem('backup-theme')).toBe('system')
    expect(screen.getByRole('button', { name: 'Tema: Sistem. Açık temaya geç' })).toBeInTheDocument()
  })

  it('opens on the stored mode', () => {
    localStorage.setItem('backup-theme', 'dark')
    render(<ThemeToggle />)
    expect(screen.getByRole('button', { name: 'Tema: Koyu. Sistem temasına geç' })).toBeInTheDocument()
  })

  it('names the current and next mode in English', async () => {
    changeLanguage('en')
    render(<ThemeToggle />)
    const user = userEvent.setup()
    expect(screen.getByRole('button', { name: 'Theme: System. Switch to light theme' })).toBeInTheDocument()
    await user.click(screen.getByRole('button'))
    expect(screen.getByRole('button', { name: 'Theme: Light. Switch to dark theme' })).toBeInTheDocument()
    await user.click(screen.getByRole('button'))
    expect(screen.getByRole('button', { name: 'Theme: Dark. Switch to system theme' })).toBeInTheDocument()
  })

  it('has no accessibility violations', async () => {
    const { container } = render(<ThemeToggle />)
    const result = await axe.run(container)
    expect(result.violations).toEqual([])
  })
})
