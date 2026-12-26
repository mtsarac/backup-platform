import { useState } from 'react'
import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { ConfigFieldInputs } from './descriptor-fields'
import type { ConfigField } from './types'

const sftpFields: ConfigField[] = [
  { name: 'host', label: 'Host', kind: 'Text', required: true, maxLength: 253 },
  { name: 'remoteBaseDirectory', label: 'Remote base directory', kind: 'Text', required: true, maxLength: 512 },
]

function Harness({ initial = '/archive' }: { initial?: string }) {
  const [values, setValues] = useState<Record<string, string>>({ host: 'sftp.internal', remoteBaseDirectory: initial })
  return <>
    <ConfigFieldInputs fields={sftpFields} values={values} onChange={(name, value) => setValues(current => ({ ...current, [name]: String(value) }))} providerType="sftp" />
    <output data-testid="value">{values.remoteBaseDirectory}</output>
  </>
}

it('keeps the ready backup-platform default without a typed path and accepts only a plain folder name', async () => {
  const onChange = vi.fn()
  const { container } = render(<ConfigFieldInputs fields={sftpFields} values={{ host: 'sftp.internal', remoteBaseDirectory: '' }} onChange={onChange} providerType="sftp" />)
  expect(screen.getByText('backup-platform')).toBeVisible()
  expect(screen.queryByLabelText('Yedeklerin saklanacağı klasör')).not.toBeInTheDocument()
  expect(screen.getByRole('textbox', { name: 'Sunucu adresi' })).toHaveValue('sftp.internal')

  await userEvent.click(screen.getByRole('button', { name: 'Değiştir' }))
  const input = screen.getByRole('textbox', { name: 'Klasör adı' })
  await userEvent.type(input, 'a/b')
  await userEvent.click(screen.getByRole('button', { name: 'Klasörü kullan' }))
  expect(screen.getByRole('alert')).toHaveTextContent('yol ayırıcı')
  expect(onChange).not.toHaveBeenCalled()

  await userEvent.clear(input)
  await userEvent.type(input, 'archive')
  await userEvent.click(screen.getByRole('button', { name: 'Klasörü kullan' }))
  expect(onChange).toHaveBeenCalledWith('remoteBaseDirectory', '/archive')
  expect(await axeViolations(container)).toEqual([])
})

it('returns to the ready default when Default is chosen', async () => {
  render(<Harness />)
  expect(screen.getByText('archive')).toBeVisible()
  await userEvent.click(screen.getByRole('button', { name: 'Varsayılan' }))
  expect(screen.getByTestId('value')).toHaveTextContent('')
  expect(screen.getByText('backup-platform')).toBeVisible()
})
