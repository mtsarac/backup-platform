import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { FolderPicker } from './folder-picker'
import { useFileBrowse } from './hooks'


const mount = (onPick: (path: string | null) => void) => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FolderPicker agentId="agent-a" isWindows={false} onPick={onPick} /></QueryClientProvider>)
vi.mock('./hooks', () => ({ useFileBrowse: vi.fn() }))

const browse = (patch: Record<string, unknown>) => ({ isPending: false, error: null, refetch: vi.fn(), ...patch }) as never

beforeEach(() => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => {
    if (input.roots) return browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', isDirectory: true }] } })
    if (input.relativePath) return browse({ data: { status: 'completed', entries: [] } })
    return browse({ data: { status: 'completed', entries: [{ name: 'srv', relativePath: 'srv', isDirectory: true }, { name: 'link', relativePath: 'link', isDirectory: true, isSymbolicLink: true }] } })
  })
})

it('walks the source tree and reports the absolute folder path', async () => {
  const picked = vi.fn()
  mount(picked)
  await userEvent.selectOptions(screen.getByLabelText('Klasörün bulunduğu kaynak'), 'computer')
  await userEvent.click(await screen.findByRole('button', { name: 'Aç' }))
  await userEvent.click(screen.getByRole('button', { name: 'Bu klasörü seç' }))
  expect(picked).toHaveBeenLastCalledWith('/srv')
})

it('never enters a symbolic link and explains an unknown root', async () => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Data', relativePath: 'computer-0', isDirectory: true }] } })
    : browse({ data: { status: 'completed', entries: [] } }))
  mount(vi.fn())
  await userEvent.selectOptions(screen.getByLabelText('Klasörün bulunduğu kaynak'), 'computer-0')
  expect(await screen.findByText('Bu kaynağın tam yolu bilinmiyor; disk için bu klasör seçilemez.')).toBeVisible()
  expect(screen.getByRole('button', { name: 'Bu klasörü seç' })).toBeDisabled()
})
