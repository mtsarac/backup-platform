import { useState } from 'react'
import { describe, expect, it } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { PasswordField } from './password-field'
import { axeViolations } from '@/test/axe'

function Harness({ showRules = true, error }: { showRules?: boolean; error?: string }) {
  const [value, setValue] = useState('')
  return <PasswordField label="Yeni şifre" value={value} onChange={setValue} showRules={showRules} error={error} required />
}

describe('PasswordField', () => {
  it('ticks the length rule live and flags a common password', async () => {
    render(<Harness />)
    const input = screen.getByLabelText(/Yeni şifre/)
    expect(screen.getByText('En az 8 karakter')).toBeInTheDocument()
    expect(screen.getByText('Yaygın bir parola değil')).toBeInTheDocument()
    await userEvent.type(input, 'kisa')
    expect(screen.getByRole('listitem', { name: /En az 8 karakter \(karşılanmadı\)$/ })).toBeInTheDocument()
    expect(screen.getByRole('listitem', { name: /Yaygın bir parola değil \(karşılandı\)$/ })).toBeInTheDocument()
    await userEvent.clear(input)
    await userEvent.type(input, 'password')
    expect(screen.getByRole('listitem', { name: /En az 8 karakter \(karşılandı\)$/ })).toBeInTheDocument()
    expect(screen.getByRole('listitem', { name: /Yaygın bir parola değil \(karşılanmadı\)$/ })).toBeInTheDocument()
    await userEvent.clear(input)
    await userEvent.type(input, 'passwordx')
    expect(screen.getByRole('listitem', { name: /En az 8 karakter \(karşılandı\)$/ })).toBeInTheDocument()
    expect(screen.getByRole('listitem', { name: /Yaygın bir parola değil \(karşılandı\)$/ })).toBeInTheDocument()
  })

  it('shows and hides the value', async () => {
    render(<Harness />)
    const input = screen.getByLabelText(/Yeni şifre/)
    expect(input).toHaveAttribute('type', 'password')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi göster' }))
    expect(input).toHaveAttribute('type', 'text')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi gizle' }))
    expect(input).toHaveAttribute('type', 'password')
  })

  it('omits the rules when showRules is false and shows the error at field level', () => {
    render(<Harness showRules={false} error="Parola en az 8 karakter olmalıdır." />)
    expect(screen.queryByText('En az 8 karakter')).not.toBeInTheDocument()
    const input = screen.getByLabelText(/Yeni şifre/)
    expect(input).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByText('Parola en az 8 karakter olmalıdır.')).toBeInTheDocument()
  })

  it('has no accessibility violations', async () => {
    const { container } = render(<Harness />)
    expect(await axeViolations(container)).toEqual([])
  })
})
