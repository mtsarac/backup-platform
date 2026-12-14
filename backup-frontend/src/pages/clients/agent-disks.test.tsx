import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { AgentDisks } from './agent-disks'
import { useCreateLocalDisk, useDeleteLocalDisk, useLocalDisks } from '@/features/local-disks/hooks'

vi.mock('@/features/local-disks/hooks', () => ({ useLocalDisks: vi.fn(), useCreateLocalDisk: vi.fn(), useDeleteLocalDisk: vi.fn() }))
vi.mock('@/features/file-browsing/folder-picker', () => ({
  FolderPicker: (props: { onPick: (path: string | null) => void }) => <button type="button" onClick={() => props.onPick('/srv/backups')}>Klasör seç</button>,
}))

const create = { mutate: vi.fn((_input, options) => options?.onSuccess?.()), isPending: false, error: null, reset: vi.fn() }
const remove = { mutate: vi.fn((_id, options) => options?.onSuccess?.()), isPending: false, error: null, reset: vi.fn() }

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(useLocalDisks).mockReturnValue({ data: [{ id: 'd1', name: 'Yedek diski', agentId: 'agent-a', path: '/srv/disk', totalBytes: 1000, freeBytes: 400, capacityStatus: 'Available' }], isPending: false, error: null, refetch: vi.fn() } as never)
  vi.mocked(useCreateLocalDisk).mockReturnValue(create as never)
  vi.mocked(useDeleteLocalDisk).mockReturnValue(remove as never)
})

it('lists a disk with its folder, free space and the same-machine warning', () => {
  render(<AgentDisks agentId="agent-a" isWindows={false} />)
  expect(screen.getByText('/srv/disk')).toBeVisible()
  expect(screen.getByText('400 B')).toBeVisible()
  expect(screen.getByText('Kullanılabilir')).toBeVisible()
  expect(screen.getByText(/bilgisayar kaybolursa üzerindeki kopya da kaybolur/)).toBeVisible()
})

it('adds a disk from the folder picker and removes one after confirmation', async () => {
  render(<AgentDisks agentId="agent-a" isWindows={false} />)
  await userEvent.click(screen.getByRole('button', { name: 'Disk ekle' }))
  const dialog = within(await screen.findByRole('dialog'))
  await userEvent.type(dialog.getByLabelText(/Disk adı/), 'İkinci disk')
  await userEvent.click(dialog.getByRole('button', { name: 'Klasör seç' }))
  await userEvent.click(dialog.getByRole('button', { name: 'Diski ekle' }))
  expect(create.mutate).toHaveBeenCalledWith({ name: 'İkinci disk', path: '/srv/backups' }, expect.anything())

  await userEvent.click(screen.getByRole('button', { name: 'İşlemler - Yedek diski' }))
  await userEvent.click(await screen.findByRole('menuitem', { name: 'Diski kaldır' }))
  await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Diski kaldır' }))
  expect(remove.mutate).toHaveBeenCalledWith('d1', expect.anything())
})

it('has no detectable accessibility violations', async () => {
  const { container } = render(<AgentDisks agentId="agent-a" isWindows={false} />)
  const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } })
  expect(result.violations).toEqual([])
})
