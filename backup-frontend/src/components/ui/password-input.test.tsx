import axe from 'axe-core'
import { cleanup, screen } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { useState } from 'react'
import { afterEach, describe, expect, it } from 'vitest'
import { Field } from './field'
import { PasswordInput } from './password-input'

afterEach(cleanup)

function Form() {
  const [value, setValue] = useState('')
  return <Field label="Şifre" required>
    {(control) => <PasswordInput {...control} value={value} autoComplete="current-password" onChange={(e) => setValue(e.target.value)} required />}
  </Field>
}

describe('PasswordInput', () => {
  it('shows a masked password behind an accessible show toggle reachable by keyboard', async () => {
    render(<Form />)
    const input = screen.getByLabelText(/^Şifre( \*)?$/)
    expect(input).toHaveAttribute('type', 'password')
    await userEvent.type(input, 'correct horse')
    const toggle = screen.getByRole('button', { name: 'Şifreyi göster' })
    expect(toggle).toHaveAttribute('aria-pressed', 'false')
    expect(toggle).toHaveAttribute('aria-controls', input.id)
    await userEvent.tab()
    expect(toggle).toHaveFocus()
    await userEvent.keyboard('{Enter}')
    expect(input).toHaveAttribute('type', 'text')
    expect(screen.getByRole('button', { name: 'Şifreyi gizle' })).toHaveAttribute('aria-pressed', 'true')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi gizle' }))
    expect(input).toHaveAttribute('type', 'password')
    expect(screen.getByRole('button', { name: 'Şifreyi göster' })).toHaveAttribute('aria-pressed', 'false')
  })

  it('keeps the typed value and label association when revealed', async () => {
    render(<Form />)
    const input = screen.getByLabelText(/^Şifre( \*)?$/)
    await userEvent.type(input, 'a-long-passphrase-1')
    await userEvent.click(screen.getByRole('button', { name: 'Şifreyi göster' }))
    expect(screen.getByLabelText(/^Şifre( \*)?$/)).toHaveValue('a-long-passphrase-1')
  })

  it('has no axe violations', async () => {
    const { container } = render(<Form />)
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })
})
