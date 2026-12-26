import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { changeLanguage } from '@/lib/i18n/runtime'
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
it('distinguishes roots with the same label by their reference', async () => {
  const user = userEvent.setup()
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Data', relativePath: 'd-drive', isDirectory: true }, { name: 'Data', relativePath: 'e-drive', isDirectory: true }] } })
    : browse({ data: { status: 'completed', entries: [] } }))
  mount([], vi.fn())
  await user.click(screen.getByRole('combobox', { name: 'Kaynak klasörü' }))
  expect(await screen.findByRole('option', { name: /Data\s*d-drive/ })).toBeVisible()
  expect(screen.getByRole('option', { name: /Data\s*e-drive/ })).toBeVisible()
})

it('keeps unique root labels without a reference suffix', async () => {
  const user = userEvent.setup()
  mount([], vi.fn())
  await user.click(screen.getByRole('combobox', { name: 'Kaynak klasörü' }))
  expect(await screen.findByRole('option', { name: /^Bilgisayar$/ })).toBeVisible()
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

it('maps the whole-root choice to the root path', async () => {
  const user = userEvent.setup()
  const onSelectedChange = vi.fn()
  mount([], onSelectedChange)
  await user.click(await screen.findByRole('checkbox', { name: 'Klasörün tamamı' }))
  expect(onSelectedChange).toHaveBeenLastCalledWith(['.'])
})

it('shows a saved whole-root selection as checked and clears it', async () => {
  const user = userEvent.setup()
  const onSelectedChange = vi.fn()
  mount(['.'], onSelectedChange)
  const wholeRoot = await screen.findByRole('checkbox', { name: 'Klasörün tamamı' })
  expect(wholeRoot).toBeChecked()
  await user.click(wholeRoot)
  expect(onSelectedChange).toHaveBeenLastCalledWith([])
})

it('lists nothing as selected before a source is chosen', async () => {
  mount([], vi.fn())
  expect(await screen.findByRole('checkbox', { name: 'Klasörün tamamı' })).not.toBeChecked()
  expect(screen.queryByText('Seçilenler')).not.toBeInTheDocument()
  expect(screen.queryByText('.')).not.toBeInTheDocument()
})

it('names a saved complete source in the selected list instead of a dot', async () => {
  mount(['.'], vi.fn())
  const selected = (await screen.findByText('Seçilenler')).parentElement!
  expect(within(selected).getByText('Klasörün tamamı')).toBeInTheDocument()
  expect(within(selected).queryByText('.')).not.toBeInTheDocument()
  expect(within(selected).getByRole('button', { name: 'Kaldır: Klasörün tamamı' })).toBeInTheDocument()
})

it('names a saved complete source in English instead of a dot', async () => {
  changeLanguage('en')
  try {
    mount(['.'], vi.fn())
    const selected = (await screen.findByText('Selected')).parentElement!
    expect(within(selected).getByText('Whole folder')).toBeInTheDocument()
    expect(within(selected).queryByText('.')).not.toBeInTheDocument()
  } finally { changeLanguage('tr') }
})

it.each([
  ['Linux', 'home/msarac/Documents'],
  ['Windows', 'Users/msarac/Documents'],
])('saves a chosen %s folder itself with its own path', async (_label, path) => {
  const user = userEvent.setup()
  const onSelectedChange = vi.fn()
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => {
    if (input.roots) return browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', isDirectory: true }] } })
    if (input.relativePath === path) return browse({ data: { status: 'completed', entries: [] } })
    return browse({ data: { status: 'completed', entries: [{ name: 'Documents', relativePath: path, isDirectory: true }] } })
  })
  const view = mount([], onSelectedChange)
  await user.click(await screen.findByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await user.click(await screen.findByRole('checkbox', { name: /Documents/ }))
  expect(onSelectedChange).toHaveBeenLastCalledWith([path])
  view.rerender(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FileTreePicker agentId="agent-a" reference="computer" onReferenceChange={vi.fn()} selectedPaths={[path]} onSelectedChange={onSelectedChange} /></QueryClientProvider>)
  const selected = (await screen.findByText('Seçilenler')).parentElement!
  expect(within(selected).getByText(path)).toBeInTheDocument()
})

it('announces loading roots and disables the root picker', () => {
  vi.mocked(useFileBrowse).mockImplementation(() => ({ isPending: true, error: null, refetch: vi.fn() }) as never)
  mount([], vi.fn())
  expect(screen.getByRole('status')).toHaveTextContent('Kaynaklar yükleniyor')
  expect(screen.getByRole('combobox', { name: 'Kaynak klasörü' })).toBeDisabled()
})

it('says the listing is truncated', async () => {
  const user = userEvent.setup()
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', isDirectory: true }] } })
    : browse({ data: { status: 'completed', entries: [{ name: 'a.txt', relativePath: 'a.txt', isDirectory: false }], truncated: true } }))
  mount([], vi.fn())
  await user.click(await screen.findByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Liste uzun olduğu için ilk bölüm gösteriliyor.')).toBeInTheDocument()
})

it('warns when a level cannot be listed', async () => {
  const user = userEvent.setup()
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', isDirectory: true }] } })
    : browse({ data: { status: 'failed', errorCode: 'timeout', entries: [] } }))
  mount([], vi.fn())
  await user.click(await screen.findByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')).toBeInTheDocument()
})

it('shows a permission message instead of an offline message when access is denied', async () => {
  const user = userEvent.setup()
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', isDirectory: true }] } })
    : browse({ data: { status: 'failed', errorCode: 'access_denied', entries: [] } }))
  const { container } = mount([], vi.fn())
  await user.click(await screen.findByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  expect(await screen.findByText('Bu klasörü açma izni yok.')).toBeInTheDocument()
  expect(screen.queryByText(/Bilgisayarın çevrimiçi olduğundan emin olun/)).not.toBeInTheDocument()
  expect(await axeViolations(container)).toEqual([])
})
