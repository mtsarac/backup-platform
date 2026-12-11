import { useState, type ReactNode } from 'react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor } from '@/test/render'
import { describe, expect, it, vi } from 'vitest'
import { createFileBrowse, getFileBrowse } from './api'
import { FileSourcePicker } from './file-source-picker'
import type { FileBrowseEntry, FileBrowseStatus } from './types'
import { axeViolations } from '@/test/axe'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('./api', () => ({ createFileBrowse: vi.fn(), getFileBrowse: vi.fn() }))

const entry = (name: string, relativePath: string, isDirectory = false, sizeBytes: number | null = null) =>
  ({ name, relativePath, isDirectory, isSymbolicLink: false, sizeBytes })

function completed(entries: FileBrowseEntry[]): FileBrowseStatus {
  return { id: 'browse-1', status: 'completed', kind: 'entries', entries, truncated: false, cached: false }
}

function wrapper({ children }: { children: ReactNode }) {
  return <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
}

function mockListings() {
  vi.mocked(createFileBrowse).mockImplementation((_tenant, _agent, request) => {
    if (request.roots) return Promise.resolve(completed([entry('Belgeler', 'documents', true)]))
    if (request.relativePath === 'docs') return Promise.resolve(completed([entry('report.pdf', 'docs/report.pdf', false, 3)]))
    return Promise.resolve(completed([entry('docs', 'docs', true), entry('notes.txt', 'notes.txt', false, 5)]))
  })
  vi.mocked(getFileBrowse).mockResolvedValue(completed([]))
}

function Harness({ onSelected }: { onSelected?: (paths: string[]) => void }) {
  const [reference, setReference] = useState('documents')
  const [selected, setSelected] = useState<string[]>([])
  return <FileSourcePicker agentId="agent-a" reference={reference}
    onReferenceChange={setReference} selectedPaths={selected}
    onSelectedChange={paths => { setSelected(paths); onSelected?.(paths) }} />
}

describe('dosya kaynağı seçici', () => {
  it('opens folders with a breadcrumb, shows type and size, and selects folders and files together', async () => {
    mockListings()
    const onSelected = vi.fn()
    const { container } = render(<Harness onSelected={onSelected} />, { wrapper })
    expect(await screen.findByText('notes.txt')).toBeInTheDocument()
    expect(screen.getByText(/Dosya/)).toBeInTheDocument()
    expect(screen.getByText(/5 B/)).toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'Aç: docs klasörü' }))
    expect(await screen.findByText('report.pdf')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Belgeler' })).toBeInTheDocument()

    fireEvent.click(screen.getByRole('button', { name: 'Belgeler' }))
    await waitFor(() => expect(screen.getByText('notes.txt')).toBeInTheDocument())
    fireEvent.click(screen.getByLabelText('docs'))
    fireEvent.click(screen.getByLabelText('notes.txt'))
    expect(onSelected).toHaveBeenLastCalledWith(['docs', 'notes.txt'])
    expect(await axeViolations(container)).toEqual([])
  })

  it('filters the current level by search text', async () => {
    mockListings()
    render(
      <FileSourcePicker agentId="agent-a" reference="documents" onReferenceChange={vi.fn()} selectedPaths={[]} onSelectedChange={vi.fn()} />,
      { wrapper },
    )
    await screen.findByText('notes.txt')
    fireEvent.change(screen.getByLabelText('Klasör veya dosya ara'), { target: { value: 'notes' } })
    await waitFor(() => expect(screen.queryByText('docs')).not.toBeInTheDocument())
    expect(screen.getByText('notes.txt')).toBeInTheDocument()
  })

  it('shows a failed listing with a retry instead of an empty tree', async () => {
    vi.mocked(createFileBrowse).mockImplementation((_tenant, _agent, request) =>
      request.roots
        ? Promise.resolve(completed([entry('Belgeler', 'documents', true)]))
        : Promise.resolve({ id: 'browse-9', status: 'failed', kind: 'entries', entries: [], errorCode: 'unavailable' }))
    vi.mocked(getFileBrowse).mockResolvedValue(completed([]))
    render(
      <FileSourcePicker agentId="agent-a" reference="documents" onReferenceChange={vi.fn()} selectedPaths={[]} onSelectedChange={vi.fn()} />,
      { wrapper },
    )
    expect(await screen.findByText(/listelenemedi/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Tekrar dene/ })).toBeInTheDocument()
  })
  it('does not show the default whole-root path as a phantom selection before a root is chosen', async () => {
    mockListings()
    render(
      <FileSourcePicker agentId="agent-a" reference="" onReferenceChange={vi.fn()} selectedPaths={['.']} onSelectedChange={vi.fn()} />,
      { wrapper },
    )
    expect(await screen.findByRole('option', { name: 'Belgeler' })).toBeInTheDocument()
    expect(screen.queryByText('/.')).not.toBeInTheDocument()
    expect(screen.queryByText('Seçilenler')).not.toBeInTheDocument()
  })
  it('offers an explicit whole-root choice that maps to the root path', async () => {
    mockListings()
    const onSelectedChange = vi.fn()
    render(<FileSourcePicker agentId="agent-a" reference="documents" onReferenceChange={vi.fn()} selectedPaths={[]} onSelectedChange={onSelectedChange} />, { wrapper })
    await screen.findByText('notes.txt')
    fireEvent.click(screen.getByLabelText('Klasörün tamamı'))
    expect(onSelectedChange).toHaveBeenCalledWith(['.'])
  })

  it('shows a saved whole-root selection as checked without a phantom path row', async () => {
    mockListings()
    const onSelectedChange = vi.fn()
    render(<FileSourcePicker agentId="agent-a" reference="documents" onReferenceChange={vi.fn()} selectedPaths={['.']} onSelectedChange={onSelectedChange} />, { wrapper })
    await screen.findByText('notes.txt')
    expect(screen.getByLabelText('Klasörün tamamı')).toBeChecked()
    expect(screen.queryByText('Belgeler/.')).not.toBeInTheDocument()
    fireEvent.click(screen.getByLabelText('Klasörün tamamı'))
    expect(onSelectedChange).toHaveBeenCalledWith([])
  })

  it('announces while the root folders are still loading', async () => {
    vi.mocked(createFileBrowse).mockImplementation((_tenant, _agent, request) => request.roots ? new Promise(() => {}) : Promise.resolve(completed([])))
    vi.mocked(getFileBrowse).mockResolvedValue(completed([]))
    render(<FileSourcePicker agentId="agent-a" reference="" onReferenceChange={vi.fn()} selectedPaths={[]} onSelectedChange={vi.fn()} />, { wrapper })
    expect(await screen.findByRole('status')).toHaveTextContent(/yükleniyor/)
    expect(screen.getByLabelText('Kaynak klasörü')).toBeDisabled()
  })

  it('says search only covers the entries shown when the listing is truncated', async () => {
    vi.mocked(createFileBrowse).mockImplementation((_tenant, _agent, request) => Promise.resolve(request.roots ? completed([entry('Belgeler', 'documents', true)]) : { ...completed([entry('notes.txt', 'notes.txt', false, 5)]), truncated: true }))
    vi.mocked(getFileBrowse).mockResolvedValue(completed([]))
    render(<FileSourcePicker agentId="agent-a" reference="documents" onReferenceChange={vi.fn()} selectedPaths={[]} onSelectedChange={vi.fn()} />, { wrapper })
    expect(await screen.findByText(/yalnızca gösterilen/)).toBeInTheDocument()
    expect(screen.queryByText(/aramayı kullanın/)).not.toBeInTheDocument()
  })
})
