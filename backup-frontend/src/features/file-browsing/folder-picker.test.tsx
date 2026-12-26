import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { FolderPicker } from './folder-picker'
import { useCreateFileBrowseDirectory, useFileBrowse } from './hooks'

vi.mock('./hooks', () => ({ useFileBrowse: vi.fn(), useCreateFileBrowseDirectory: vi.fn() }))

const browse = (patch: Record<string, unknown>) => ({ isPending: false, error: null, refetch: vi.fn(), ...patch }) as never
const mount = (onPick: (path: string | null) => void, initial?: string, canCreateFolder = false) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FolderPicker agentId="agent-a" isWindows={false} initial={initial} canCreateFolder={canCreateFolder} onPick={onPick} /></QueryClientProvider>)

beforeEach(() => {
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue({ isPending: false, mutate: vi.fn() } as never)
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => {
    if (input.roots) {
      return browse({
        data: {
          status: 'completed',
          entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true, totalBytes: 2_000_000_000, freeBytes: 1_200_000_000 }],
        },
      })
    }
    if (input.reference !== 'computer') return browse({ data: { status: 'completed', entries: [] } })
    if (input.relativePath === 'srv') return browse({ data: { status: 'completed', entries: [{ name: 'backups', relativePath: 'srv/backups', isDirectory: true }] } })
    if (input.relativePath) return browse({ data: { status: 'completed', entries: [] } })
    return browse({ data: { status: 'completed', entries: [{ name: 'srv', relativePath: 'srv', isDirectory: true }, { name: 'link', relativePath: 'link', isDirectory: true, isSymbolicLink: true }] } })
  })
})

it('lists disks with free space, walks the tree lazily, and reports the absolute folder path', async () => {
  const picked = vi.fn()
  const { container } = mount(picked)
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  const option = await screen.findByRole('option', { name: /Bilgisayar/ })
  expect(option.textContent).toContain('boş')
  await userEvent.click(option)
  expect(screen.getByRole('treeitem')).toHaveAttribute('aria-expanded', 'false')
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(await screen.findByRole('button', { name: 'Aç: srv' }))
  await userEvent.click(await screen.findByRole('button', { name: 'backups' }))
  await userEvent.click(screen.getByRole('button', { name: 'Bu klasörü seç' }))
  expect(picked).toHaveBeenLastCalledWith('/srv/backups')
  expect(await axeViolations(container)).toEqual([])
})

it('creates a new folder by name, refuses path separators, and selects the created folder', async () => {
  const picked = vi.fn()
  const mutate = vi.fn((_input, options?: { onSuccess?: (status: unknown) => void }) => {
    options?.onSuccess?.({
      status: 'completed',
      entries: [{ name: 'yedekler', relativePath: 'srv/yedekler', isDirectory: true }],
    })
  })
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue({ isPending: false, mutate } as never)

  mount(picked, undefined, true)
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: /Bilgisayar/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(await screen.findByRole('button', { name: 'srv' }))
  await userEvent.click(screen.getByRole('button', { name: 'Yeni klasör' }))

  await userEvent.type(screen.getByRole('textbox', { name: /Yeni klasör adı/ }), 'a/b')
  await userEvent.click(screen.getByRole('button', { name: 'Klasörü oluştur' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('yol ayırıcı')
  expect(mutate).not.toHaveBeenCalled()

  await userEvent.clear(screen.getByRole('textbox', { name: /Yeni klasör adı/ }))
  await userEvent.type(screen.getByRole('textbox', { name: /Yeni klasör adı/ }), 'yedekler')
  await userEvent.click(screen.getByRole('button', { name: 'Klasörü oluştur' }))
  expect(mutate).toHaveBeenCalledWith({ reference: 'computer', relativePath: 'srv', name: 'yedekler' }, expect.any(Object))
  expect(picked).toHaveBeenLastCalledWith('/srv/yedekler')
})

it('clears the selected folder on disk change and commits a clicked folder', async () => {
  const picked = vi.fn()
  mount(picked, '/srv/backups')
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: /Bilgisayar/ }))
  expect(picked).toHaveBeenLastCalledWith(null)
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(await screen.findByRole('button', { name: 'Aç: srv' }))
  await userEvent.click(await screen.findByRole('button', { name: 'backups' }))
  expect(picked).toHaveBeenLastCalledWith('/srv/backups')
})

it('never shows a symbolic link and explains a root without an absolute path', async () => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Data', relativePath: 'computer-0', fullPath: null, isDirectory: true }] } })
    : browse({ data: { status: 'completed', entries: [] } }))
  mount(vi.fn())
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Data' }))
  expect(await screen.findByText('Bu kaynağın tam yolu bilinmiyor; disk için bu klasör seçilemez.')).toBeVisible()
  expect(screen.queryByRole('tree')).not.toBeInTheDocument()
})

it('shows a permission message when opening a folder is denied and the offline message on unavailable', async () => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true }] } })
    : browse({ data: { status: 'failed', errorCode: 'access_denied', entries: [] } }))
  const { container, unmount } = mount(vi.fn())
  await userEvent.click(screen.getByRole('combobox', { name: 'Klasörün bulunduğu kaynak' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Bilgisayar' }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Bu klasörü açma izni yok.')).toBeVisible()
  expect(await axeViolations(container)).toEqual([])
  unmount()

  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true }] } })
    : browse({ data: { status: 'failed', errorCode: 'unavailable', entries: [] } }))
  mount(vi.fn())
  await userEvent.click(screen.getByRole('combobox', { name: 'Klasörün bulunduğu kaynak' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Bilgisayar' }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')).toBeVisible()
})
