import { screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { ApiError } from '@/lib/api/client'
import { FolderPicker } from './folder-picker'
import { useCreateFileBrowseDirectory, useFileBrowse } from './hooks'

vi.mock('./hooks', () => ({ useFileBrowse: vi.fn(), useCreateFileBrowseDirectory: vi.fn() }))

type MutationOptions = { onSuccess?: (status: unknown) => void; onError?: (error: unknown) => void }
const browse = (patch: Record<string, unknown>) => ({ isPending: false, error: null, refetch: vi.fn(), ...patch }) as never
const create = (options?: { pending?: boolean; run?: (input: { reference: string; relativePath?: string; name: string }, callbacks?: MutationOptions) => void }) => {
  const mutate = vi.fn((input: { reference: string; relativePath?: string; name: string }, _callbacks?: MutationOptions) => options?.run?.(input, _callbacks))
  return { isPending: options?.pending ?? false, mutate }
}
const created = (input: { relativePath?: string; name: string }) => ({
  status: 'completed',
  entries: [{ name: input.name, relativePath: `${input.relativePath ? `${input.relativePath}/` : ''}${input.name}`, isDirectory: true }],
})
const mount = (onPick: (path: string | null) => void, initial?: string, canCreateFolder = false) => {
  const formSubmit = vi.fn()
  const rendered = render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <form onSubmit={(event) => { event.preventDefault(); formSubmit() }}>
        <FolderPicker agentId="agent-a" isWindows={false} initial={initial} canCreateFolder={canCreateFolder} onPick={onPick} />
      </form>
    </QueryClientProvider>,
  )
  return { ...rendered, formSubmit }
}

beforeEach(() => {
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue(create() as never)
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
  expect(screen.getByRole('tree')).toHaveAttribute('tabindex', '0')
  expect(screen.getByRole('treeitem')).toHaveAttribute('aria-expanded', 'false')
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(await screen.findByRole('button', { name: 'Aç: srv' }))
  await userEvent.click(await screen.findByRole('button', { name: 'backups' }))
  expect(picked).toHaveBeenLastCalledWith('/srv/backups')
  expect(await axeViolations(container)).toEqual([])
})

it('creates a new folder with Enter without submitting the form, announces it and keeps focus', async () => {
  const picked = vi.fn()
  const state = create({ run: (input, options) => options?.onSuccess?.(created(input)) })
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue(state as never)
  const { container, formSubmit } = mount(picked, undefined, true)
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: /Bilgisayar/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(await screen.findByRole('button', { name: 'srv' }))
  await userEvent.click(screen.getByRole('button', { name: 'Yeni klasör' }))

  await userEvent.type(screen.getByRole('textbox', { name: /Yeni klasör adı/ }), 'yedekler{Enter}')
  expect(formSubmit).not.toHaveBeenCalled()
  expect(state.mutate).toHaveBeenCalledWith(
    { reference: 'computer', relativePath: 'srv', name: 'yedekler' }, expect.any(Object),
  )
  expect(await screen.findByRole('status')).toHaveTextContent('Klasör oluşturuldu: /srv/yedekler')
  expect(document.activeElement).not.toBe(document.body)
  expect(picked).toHaveBeenLastCalledWith('/srv/yedekler')
  expect(await axeViolations(container)).toEqual([])
})

it('does not start a second folder creation while the first is pending', async () => {
  const state = create()
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue(state as never)
  const { formSubmit } = mount(vi.fn(), undefined, true)
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: /Bilgisayar/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Yeni klasör' }))
  state.isPending = true
  await userEvent.type(screen.getByRole('textbox', { name: /Yeni klasör adı/ }), 'yedekler{Enter}')
  expect(state.mutate).not.toHaveBeenCalled()
  expect(formSubmit).not.toHaveBeenCalled()
})

it('lets the server validate the folder name and shows its plain message', async () => {
  const state = create({ run: (_input, options) => options?.onError?.(new ApiError(400, { error: 'invalid_name' })) })
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue(state as never)
  mount(vi.fn(), undefined, true)
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: /Bilgisayar/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Yeni klasör' }))

  const input = screen.getByRole('textbox', { name: /Yeni klasör adı/ })
  await userEvent.type(input, '   {Enter}')
  expect(await screen.findByRole('alert')).toHaveTextContent('Bir klasör adı girin.')
  expect(state.mutate).not.toHaveBeenCalled()

  await userEvent.clear(input)
  await userEvent.type(input, 'a/b{Enter}')
  expect(state.mutate).toHaveBeenCalledWith({ reference: 'computer', relativePath: '', name: 'a/b' }, expect.any(Object))
  expect(await screen.findByRole('alert')).toHaveTextContent('255 bayt')
})

it('keeps a stored subfolder selected and uses it as the parent for new folders', async () => {
  const picked = vi.fn()
  const state = create({ run: (input, options) => options?.onSuccess?.(created(input)) })
  vi.mocked(useCreateFileBrowseDirectory).mockReturnValue(state as never)
  mount(picked, '/srv/backups', true)
  expect(screen.getByRole('combobox', { name: 'Disk' })).toHaveValue('Bilgisayar')
  expect(screen.getByText('/srv/backups')).toBeInTheDocument()
  await userEvent.click(screen.getByRole('button', { name: 'Yeni klasör' }))
  await userEvent.type(screen.getByRole('textbox', { name: /Yeni klasör adı/ }), 'raporlar{Enter}')
  expect(state.mutate).toHaveBeenCalledWith({ reference: 'computer', relativePath: 'srv/backups', name: 'raporlar' }, expect.any(Object))
  expect(picked).toHaveBeenLastCalledWith('/srv/backups/raporlar')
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
  const { container } = mount(vi.fn())
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Data' }))
  expect(await screen.findByText('Bu kaynağın tam yolu bilinmiyor; disk için bu klasör seçilemez.')).toBeVisible()
  expect(screen.queryByRole('tree')).not.toBeInTheDocument()
  expect(await axeViolations(container)).toEqual([])
})

it('shows a permission message when opening a folder is denied and the offline message on unavailable', async () => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true }] } })
    : browse({ data: { status: 'failed', errorCode: 'access_denied', entries: [] } }))
  const { container, unmount } = mount(vi.fn())
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Bilgisayar' }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Bu klasörü açma izni yok.')).toBeVisible()
  expect(await axeViolations(container)).toEqual([])
  unmount()

  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true }] } })
    : browse({ data: { status: 'failed', errorCode: 'unavailable', entries: [] } }))
  mount(vi.fn())
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Bilgisayar' }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')).toBeVisible()
})

it('preselects the ready own-disk folder with its free space', async () => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true, freeBytes: 1_200_000_000, readyStoragePath: '/var/lib/backup-platform-agent/storage' }] } })
    : browse({ data: { status: 'completed', entries: [] } }))
  const picked = vi.fn()
  const { container } = mount(picked)
  await userEvent.click(screen.getByRole('combobox', { name: 'Disk' }))
  await userEvent.click(await screen.findByRole('option', { name: 'Bilgisayar' }))
  expect(picked).toHaveBeenLastCalledWith('/var/lib/backup-platform-agent/storage')
  expect(screen.getByRole('button', { name: /Hazır klasör/ }).textContent).toContain('boş')
  expect(await axeViolations(container)).toEqual([])
})
