import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import { StatusBadge, type StatusBadgeVariant } from './status-badge'

const all: StatusBadgeVariant[] = ['success', 'warning', 'error', 'running', 'pending', 'neutral']

describe('StatusBadge', () => {
  it('always shows the caller text and an icon, never color alone', () => {
    render(<>{all.map(variant => <StatusBadge key={variant} variant={variant}>{`durum ${variant}`}</StatusBadge>)}</>)
    for (const variant of all) {
      const badge = screen.getByText(`durum ${variant}`).closest('[data-variant]')!
      expect(badge.querySelector('svg')).toHaveAttribute('aria-hidden', 'true')
    }
  })

  it('gives each variant a different icon', () => {
    render(<>{all.map(variant => <StatusBadge key={variant} variant={variant}>{variant}</StatusBadge>)}</>)
    const icons = all.map(variant => screen.getByText(variant).closest('[data-variant]')!.querySelector('svg')!.getAttribute('class'))
    expect(new Set(icons).size).toBe(all.length)
  })

  it('uses status tokens for success, warning and error', () => {
    render(<><StatusBadge variant="success">a</StatusBadge><StatusBadge variant="warning">b</StatusBadge><StatusBadge variant="error">c</StatusBadge></>)
    expect(screen.getByText('a').parentElement).toHaveClass('text-success')
    expect(screen.getByText('b').parentElement).toHaveClass('text-warning')
    expect(screen.getByText('c').parentElement).toHaveClass('text-error')
  })

  it('looks a status up in the shared dictionary', () => {
    render(<><StatusBadge status="Succeeded" /><StatusBadge status="Failed" /><StatusBadge status="Nope" /></>)
    expect(screen.getByText('Başarılı').closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(screen.getByText('Başarısız').closest('[data-variant]')).toHaveAttribute('data-variant', 'error')
    expect(screen.getByText('Bilinmiyor')).toBeInTheDocument()
  })

  it('shows a level with the central mapping, replacing StatusBadge levels', () => {
    render(<><StatusBadge level="safe">Güvende</StatusBadge><StatusBadge level="attention">Dikkat</StatusBadge><StatusBadge level="urgent">Acil</StatusBadge><StatusBadge level="running">Çalışıyor</StatusBadge><StatusBadge level="pending">Beklemede</StatusBadge><StatusBadge level="neutral">Bilinmiyor</StatusBadge></>)
    expect(screen.getByText('Güvende').closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(screen.getByText('Dikkat').closest('[data-variant]')).toHaveAttribute('data-variant', 'warning')
    expect(screen.getByText('Acil').closest('[data-variant]')).toHaveAttribute('data-variant', 'error')
    expect(screen.getByText('Çalışıyor').closest('[data-variant]')).toHaveAttribute('data-variant', 'running')
    expect(screen.getByText('Beklemede').closest('[data-variant]')).toHaveAttribute('data-variant', 'pending')
    expect(screen.getByText('Bilinmiyor').closest('[data-variant]')).toHaveAttribute('data-variant', 'neutral')
    for (const text of ['Güvende', 'Dikkat', 'Acil']) expect(screen.getByText(text).closest('[data-variant]')!.querySelector('svg')).not.toBeNull()
  })
})
