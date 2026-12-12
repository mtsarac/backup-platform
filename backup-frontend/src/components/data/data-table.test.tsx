import { describe, expect, it, vi } from 'vitest'
import { useState } from 'react'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { setViewport } from '@/test/viewport'
import { DataTable } from './data-table'
import type { Column, SortState } from './data-list'

interface Pc { id: string; name: string }
const rows: Pc[] = [{ id: '1', name: 'Ofis-PC' }, { id: '2', name: 'Depo-PC' }]
const columns: Column<Pc>[] = [{ key: 'name', header: 'Ad', sortable: true, render: pc => pc.name }]
const base = { rows, columns, keyExtractor: (pc: Pc) => pc.id, caption: 'Bilgisayarlar', emptyMessage: 'Bilgisayar yok.' }

function Counter() {
  const [count, setCount] = useState(0)
  return <button type="button" onClick={() => setCount(count + 1)}>{`Say ${count}`}</button>
}

function Host() {
  const [tick, setTick] = useState(0)
  return <>
    <button type="button" onClick={() => setTick(tick + 1)}>Yenile</button>
    <DataTable {...base} columns={[{ key: 'name', header: 'Ad', render: () => <Counter /> }]} />
  </>
}

describe('DataTable', () => {
  it('keeps the state inside a cell when the parent rerenders with inline columns', async () => {
    setViewport(true)
    render(<Host />)
    await userEvent.click(screen.getAllByRole('button', { name: 'Say 0' })[0]!)
    await userEvent.click(screen.getByRole('button', { name: 'Yenile' }))
    expect(screen.getByRole('button', { name: 'Say 1' })).toBeInTheDocument()
  })

  it('renders a table with the caption on a large screen', () => {
    setViewport(true)
    render(<DataTable {...base} />)
    const table = screen.getByRole('table', { name: 'Bilgisayarlar' })
    expect(within(table).getAllByRole('row')).toHaveLength(3)
  })

  it('pins trailing actions headers and cells to the right edge', () => {
    setViewport(true)
    const cols: Column<Pc>[] = [
      ...columns,
      { key: 'actions', card: 'actions', header: 'İşlemler', render: () => <button type="button">Sil</button> },
    ]
    render(<DataTable {...base} columns={cols} />)
    const header = screen.getByRole('columnheader', { name: 'İşlemler' })
    expect(header).toHaveClass('sticky', 'right-0', 'bg-card', 'text-right')
    const cell = screen.getAllByRole('button', { name: 'Sil' })[0]!.closest('td')
    expect(cell).toHaveClass('sticky', 'right-0', 'bg-card', 'text-right')
  })

  it('renders cards on a small screen', () => {
    setViewport(false)
    render(<DataTable {...base} />)
    expect(screen.queryByRole('table')).toBeNull()
    expect(screen.getByRole('list', { name: 'Bilgisayarlar' })).toBeInTheDocument()
  })

  it('reports the sort and asks for the opposite direction on the active column', async () => {
    setViewport(true)
    const onChange = vi.fn()
    const sort: SortState = { key: 'name', direction: 'asc', first: { name: 'asc' }, onChange }
    render(<DataTable {...base} sort={sort} />)
    expect(screen.getByRole('columnheader', { name: /Ad/ })).toHaveAttribute('aria-sort', 'ascending')
    await userEvent.click(screen.getByRole('button', { name: /Ad/ }))
    expect(onChange).toHaveBeenCalledWith('name', 'desc')
  })

  it('shows loading without rows', () => {
    render(<DataTable {...base} isPending />)
    expect(screen.getByRole('status', { name: 'Bilgisayarlar' })).toBeInTheDocument()
    expect(screen.queryByRole('table')).toBeNull()
  })

  it('shows an error with a retry', async () => {
    const onRetry = vi.fn()
    render(<DataTable {...base} error={new Error('boom')} onRetry={onRetry} />)
    await userEvent.click(screen.getByRole('button', { name: /tekrar|dene|yenile/i }))
    expect(onRetry).toHaveBeenCalled()
  })

  it('shows the empty message and clears filters', async () => {
    const onClearFilters = vi.fn()
    render(<DataTable {...base} rows={[]} onClearFilters={onClearFilters} />)
    expect(screen.getByText('Bilgisayar yok.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(onClearFilters).toHaveBeenCalled()
  })

  it('pages through the pagination props', async () => {
    const onPageChange = vi.fn()
    render(<DataTable {...base} pagination={{ page: 1, pageSize: 2, totalCount: 5, onPageChange }} />)
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(onPageChange).toHaveBeenCalledWith(2)
  })

  it('falls back to the last page when the page is past the end', () => {
    const onPageChange = vi.fn()
    render(<DataTable {...base} pagination={{ page: 9, pageSize: 2, totalCount: 5, onPageChange }} />)
    expect(onPageChange).toHaveBeenCalledWith(3, { replace: true })
  })

  it('does not clamp while the page is fetching', () => {
    const onPageChange = vi.fn()
    render(<DataTable {...base} pagination={{ page: 9, pageSize: 2, totalCount: 5, onPageChange, disabled: true }} />)
    expect(onPageChange).not.toHaveBeenCalled()
    expect(screen.getByRole('button', { name: 'Önceki' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Sonraki' })).toBeDisabled()
  })

  it('renders no pager when there are no records', () => {
    render(<DataTable {...base} rows={[]} pagination={{ page: 1, pageSize: 2, totalCount: 0, onPageChange: vi.fn() }} />)
    expect(screen.queryByRole('navigation')).not.toBeInTheDocument()
  })
})
