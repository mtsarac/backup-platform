import { useState } from 'react'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, expect, it, vi } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { FileTreePicker } from './file-tree-picker'
import { useFileBrowse } from './hooks'

vi.mock('./hooks', () => ({ useFileBrowse: vi.fn() }))

const browse = (patch: Record<string, unknown>) => ({ isPending: false, error: null, refetch: vi.fn(), ...patch }) as never

const mount = (selected: readonly string[], onSelectedChange: (paths: string[]) => void) =>
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><FileTreePicker agentId="agent-a" reference="computer" onReferenceChange={vi.fn()} selectedPaths={selected} onSelectedChange={onSelectedChange} /></QueryClientProvider>)
beforeEach(() => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => {
    if (input.roots) return browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', isDirectory: true }] } })
    if (input.relativePath === 'Muhasebe') return browse({ data: { status: 'completed', entries: [
      { name: 'faturalar', relativePath: 'Muhasebe/faturalar', isDirectory: true },
      { name: 'arşiv', relativePath: 'Muhasebe/arşiv', isDirectory: true },
      { name: 'rapor.txt', relativePath: 'Muhasebe/rapor.txt', isDirectory: false },
    ] } })
    return browse({ data: { status: 'completed', entries: [{ name: 'Muhasebe', relativePath: 'Muhasebe', isDirectory: true }, { name: 'beli.txt', relativePath: 'beli.txt', isDirectory: false }] } })
  })
})

function Harness() {
  const [selectedPaths, setSelectedPaths] = useState<string[]>([])
  const [excludes, setExcludes] = useState<string[]>([])
  return <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <FileTreePicker agentId="agent-a" reference="computer" onReferenceChange={() => {}}
      selectedPaths={selectedPaths} onSelectedChange={setSelectedPaths} excludes={excludes} onExcludesChange={setExcludes} />
    <output data-testid="excludes">{excludes.join('|')}</output>
  </QueryClientProvider>
}

it('takes ticks away below a chosen folder and summarizes the excluded subfolders', async () => {
  const { container } = render(<Harness />)
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(screen.getByRole('checkbox', { name: 'Muhasebe' }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Muhasebe' }))
  await screen.findAllByRole('checkbox', { name: 'faturalar' })
  await userEvent.click(screen.getAllByRole('checkbox', { name: 'faturalar' }).at(-1)!)
  await userEvent.click(screen.getAllByRole('checkbox', { name: 'arşiv' }).at(-1)!)
  expect(screen.getByTestId('excludes')).toHaveTextContent('Muhasebe/faturalar/**|Muhasebe/arşiv/**')
  expect(screen.getByText('Muhasebe, 2 alt klasör hariç')).toBeVisible()
  await userEvent.click(screen.getByRole('checkbox', { name: 'faturalar hariç' }))
  expect(screen.getByTestId('excludes')).toHaveTextContent('Muhasebe/arşiv/**')
  expect(screen.getByText('Muhasebe, 1 alt klasör hariç')).toBeVisible()
  expect(await axeViolations(container)).toEqual([])
})

it('maps the whole-root choice to the root path', async () => {
  const user = userEvent.setup()

  const onSelectedChange = vi.fn()
  mount([], onSelectedChange)
  await user.click(await screen.findByRole('checkbox', { name: 'Klasörün tamamı' }))
  expect(onSelectedChange).toHaveBeenLastCalledWith(['.'])
})

it('escapes wildcard characters in chosen names and excludes single files below a selected folder', async () => {
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => input.roots
    ? browse({ data: { status: 'completed', entries: [{ name: 'Computer', relativePath: 'computer', fullPath: '/', isDirectory: true }] } })
    : input.relativePath === 'root'
      ? browse({ data: { status: 'completed', entries: [{ name: 'a*b', relativePath: 'root/a*b', isDirectory: true }, { name: 'file[1].tmp', relativePath: 'root/file[1].tmp', isDirectory: false }] } })
      : browse({ data: { status: 'completed', entries: [{ name: 'root', relativePath: 'root', isDirectory: true }] } }))
  const { container } = render(<Harness />)
  await userEvent.click(screen.getByRole('button', { name: 'Aç: Bilgisayar klasörü' }))
  await userEvent.click(screen.getByRole('checkbox', { name: 'root' }))
  await userEvent.click(screen.getByRole('button', { name: 'Aç: root' }))
  await userEvent.click(screen.getAllByRole('checkbox', { name: 'a*b' }).at(-1)!)
  await userEvent.click(screen.getAllByRole('checkbox', { name: 'file[1].tmp' }).at(-1)!)
  expect(screen.getByRole('checkbox', { name: 'file[1].tmp hariç' })).not.toBeChecked()
  expect(screen.getByTestId('excludes')).toHaveTextContent(String.raw`root/a\*b/**|root/file\[1\].tmp`)
  await userEvent.click(screen.getByRole('checkbox', { name: 'a*b hariç' }))
  await userEvent.click(screen.getByRole('checkbox', { name: 'file[1].tmp hariç' }))
  expect(screen.getByTestId('excludes').textContent).toBe('')
  expect(await axeViolations(container)).toEqual([])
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
it('offers ready advanced exclusions without a typed pattern', async () => {
  const { container } = render(<Harness />)
  await userEvent.click(screen.getByRole('button', { name: 'Gelişmiş' }))
  await userEvent.click(screen.getByRole('checkbox', { name: 'Geçici dosyalar' }))
  expect(screen.getByTestId('excludes')).toHaveTextContent('**/*.tmp|**/~$*')
  await userEvent.click(screen.getByRole('checkbox', { name: 'Önbellekler' }))
  expect(screen.getByTestId('excludes')).toHaveTextContent('**/*.tmp|**/~$*|**/.cache/**')
  await userEvent.click(screen.getByRole('checkbox', { name: 'node_modules' }))
  expect(screen.getByTestId('excludes')).toHaveTextContent('**/*.tmp|**/~$*|**/.cache/**|**/node_modules/**')
  expect(screen.queryByRole('textbox', { name: /hariç/ })).not.toBeInTheDocument()
  expect(await axeViolations(container)).toEqual([])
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
