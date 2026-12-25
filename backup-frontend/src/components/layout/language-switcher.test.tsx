import { describe, it, expect } from 'vitest'
import { screen, fireEvent } from '@testing-library/react'
import { render } from '@/test/render'
import { tx, useLanguage } from '@/lib/i18n'
import { LanguageSwitcher } from './language-switcher'

function TestConsumer() {
  const { language } = useLanguage()
  return (
    <div>
      <span data-testid="current-lang">{language}</span>
      <span data-testid="translated-title">{tx("Ana sayfa")}</span>
      <span data-testid="translated-backup">{tx("Yedekleme işleri")}</span>
      <LanguageSwitcher />
    </div>
  )
}

describe('LanguageSwitcher', () => {
  it('switches the whole UI between Turkish and English and remembers the choice', () => {
    render(<TestConsumer />)
    expect(screen.getByTestId('current-lang')).toHaveTextContent('tr')
    expect(screen.getByTestId('translated-title')).toHaveTextContent('Ana sayfa')
    expect(screen.getByTestId('translated-backup')).toHaveTextContent('Yedekleme işleri')

    fireEvent.click(screen.getByRole('button', { name: /Dili değiştir/ }))
    expect(screen.getByTestId('current-lang')).toHaveTextContent('en')
    expect(screen.getByTestId('translated-title')).toHaveTextContent('Home')
    expect(screen.getByTestId('translated-backup')).toHaveTextContent('Backup jobs')
    expect(localStorage.getItem('bp_language')).toBe('en')
    expect(document.documentElement.lang).toBe('en')

    fireEvent.click(screen.getByRole('button', { name: /Change language/ }))
    expect(screen.getByTestId('current-lang')).toHaveTextContent('tr')
    expect(localStorage.getItem('bp_language')).toBe('tr')
  })

  it('marks the active language by weight and underline, not colour or opacity alone, and keeps the visible text in the accessible name', () => {
    const { container } = render(<LanguageSwitcher />)
    const button = screen.getByRole('button', { name: /Dili değiştir/ })
    expect(button).toHaveAccessibleName(expect.stringContaining('TR / EN'))
    const [tr, en] = [screen.getByText('TR'), screen.getByText('EN')]
    expect(tr.closest('[aria-current]')).toHaveAttribute('aria-current', 'true')
    expect(tr.closest('.font-bold')).toHaveClass('font-bold', 'underline')
    expect(en.closest('[aria-current]')).toBeNull()
    expect(en.closest('.underline')).toBeNull()

    fireEvent.click(button)
    expect(screen.getByTitle('Change language')).toHaveAccessibleName('TR / EN: Change language')
    expect(screen.getByText('EN').closest('[aria-current]')).toHaveAttribute('aria-current', 'true')
    expect(screen.getByText('TR').closest('[aria-current]')).toBeNull()
    for (const span of container.querySelectorAll('button > span')) expect(span.className).not.toMatch(/opacity/)
    expect(container.querySelector('[aria-hidden="true"]:not(svg)')).toHaveTextContent('/')
  })
})
