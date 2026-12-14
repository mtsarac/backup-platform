import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { FileTreePicker } from './file-tree-picker'
import { useFileBrowse } from './hooks'
import { axeViolations } from '@/test/axe'

vi.mock('./hooks', () => ({ useFileBrowse: vi.fn() }))

const browse = (patch: Record<string, unknown>) => ({ isPending: false, error: null, refetch: vi.fn(), ...patch }) as never
const mount = (selected: readonly string[], onSelectedChange: (paths: string[]) => void) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FileTreePicker agentId="agent-a" reference="computer" onReferenceChange={vi.fn()} selectedPaths={selected} onSelectedChange={onSelectedChange} /></QueryClientProvider>)

beforeEach(() => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => {
    if (input.roots) return browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true }] } })
    if (input.relativePath === 'srv') return browse({ data: { status: 'completed', entries: [{ name: 'backups', relativePath: 'srv/backups', isDirectory: true }, { name: 'notes.txt', relativePath: 'srv/notes.txt', isDirectory: false, sizeBytes: 12 }] } })
    if (input.relativePath) return browse({ data: { status: 'completed', entries: [] } })
    return browse({ data: { status: 'completed', entries: [{ name: 'srv', relativePath: 'srv', isDirectory: true }] } })
  })
})

it('picks folders and files from the tree and removes a pick again', async () => {
  const user = userEvent.setup()
  const onSelectedChange = vi.fn()
  const { container, rerender } = mount([], onSelectedChange)
  await user.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await user.click(await screen.findByRole('button', { name: 'Aç: srv' }))
  expect(await screen.findByRole('checkbox', { name: /backups/ })).toBeVisible()
  await user.click(screen.getByRole('checkbox', { name: /backups/ }))
  expect(onSelectedChange).toHaveBeenLastCalledWith(['srv/backups'])
  await user.click(screen.getByRole('checkbox', { name: /notes.txt/ }))
  expect(onSelectedChange).toHaveBeenLastCalledWith(['srv/notes.txt'])
  rerender(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FileTreePicker agentId="agent-a" reference="computer" onReferenceChange={vi.fn()} selectedPaths={['srv/backups']} onSelectedChange={onSelectedChange} /></QueryClientProvider>)
  await user.click(await screen.findByRole('button', { name: 'Kaldır: srv/backups' }))
  expect(onSelectedChange).toHaveBeenLastCalledWith([])
  expect(await axeViolations(container)).toEqual([])
})
it('offers no free-text path field', async () => {
  mount([], vi.fn())
  expect(screen.queryByRole('textbox')).not.toBeInTheDocument()
  expect(screen.queryByRole('searchbox')).not.toBeInTheDocument()
})
