import { describe, expect, it, vi } from 'vitest'
import { useState } from 'react'
import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { setViewport, setViewportWidth } from '@/test/viewport'
import { DataTable } from './data-table'
import type { Column, SortState } from './data-list'

interface Pc { id: string; name: string }
const rows: Pc[] = [{ id: '1', name: 'Ofis-PC' }, { id: '2', name: 'Depo-PC' }]
const columns: Column<Pc>[] = [{ key: 'name', header: 'Ad', sortable: true, render: pc => pc.name }]
const base = { rows, columns, keyExtractor: (pc: Pc) => pc.id, caption: 'Bilgisayarlar', emptyMessage: 'Bilgisayar yok.', exception: 'few-rows-one-field' as const }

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

  it('keeps every row control at the control target, with focus drawn inside', () => {
    setViewport(true)
    const cols: Column<Pc>[] = [
      { key: 'name', header: 'Ad', sortable: true, render: pc => <a href={`#${pc.id}`}>{pc.name}</a> },
      { key: 'actions', card: 'actions', header: 'İşlemler', render: () => <button type="button" disabled>Sil</button> },
    ]
    render(<DataTable {...base} columns={cols} rows={[...rows, { id: '3', name: 'Üçüncü' }]} rowActions={() => <button type="button">Aç</button>} selection={{ selected: [], onChange: vi.fn() }} sort={{ key: 'name', direction: 'asc', first: { name: 'asc' }, onChange: vi.fn() }} />)
    const body = screen.getAllByRole('row').slice(1)
    expect(body).toHaveLength(3)
    for (const row of body) {
      expect(row).toHaveClass('h-control')
      for (const cell of within(row).getAllByRole('cell')) {
        expect(cell).toHaveClass('h-control', cell.classList.contains('sticky') ? 'py-0' : 'py-1.5')
        expect(cell.className).not.toMatch(/(?:^|\s)min-[hw]-0!?(?:\s|$)/)
        expect(cell.className).not.toContain('ring-inset')
        expect(cell.className).not.toContain('outline-offset')
      }
    }
    const controls = [
      ...screen.getAllByRole('button', { name: /İşlemler/ }),
      screen.getByRole('button', { name: 'Ad' }),
      ...screen.getAllByRole('checkbox'),
    ]
    for (const control of controls) {
      expect(control.className).toContain('min-h-control')
      expect(control.className).not.toMatch(/(?:^|\s)(?:size-6|min-h-0|min-w-0)!?(?:\s|$)/)
    }
    const select = screen.getAllByRole('checkbox')[0]!
    expect(select).toHaveClass('min-h-control', 'min-w-control')
    expect(select.querySelector('span')).toHaveClass('size-4')
    expect(screen.getByRole('button', { name: 'Ad' })).toHaveClass('min-w-control')
    expect(screen.getAllByRole('link')[0]!.closest('td')).toHaveClass('[&_a]:px-1', '[&_a]:-mx-1')
  })

  it('puts the table in a focusable, named scroll group', () => {
    setViewport(true)
    render(<DataTable {...base} />)
    const region = screen.getByRole('group', { name: 'Bilgisayarlar' })
    expect(region).toHaveAttribute('tabindex', '0')
    expect(region).toHaveClass('min-w-0')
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
    render(<DataTable {...base} rows={[]} filtering onClearFilters={onClearFilters} />)
    expect(screen.getByText('Filtrelere uygun kayıt bulunamadı.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(onClearFilters).toHaveBeenCalled()
  })

  it('shows emptyAction when nothing is filtered even if onClearFilters is passed', () => {
    render(<DataTable {...base} rows={[]} emptyAction={<button type="button">Bilgisayar ekle</button>} onClearFilters={vi.fn()} />)
    expect(screen.getByRole('button', { name: 'Bilgisayar ekle' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
  })

  it('hides emptyAction when filtering has no results', () => {
    render(<DataTable {...base} rows={[]} filtering emptyAction={<button type="button">Bilgisayar ekle</button>} onClearFilters={vi.fn()} />)
    expect(screen.queryByRole('button', { name: 'Bilgisayar ekle' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Filtreleri temizle' })).toBeInTheDocument()
  })

  it('keeps its rows and shows the last data time when the backend marks the data stale', () => {
    render(<DataTable {...base} staleData={{ lastDataAt: '2026-12-20T10:30:00Z' }} />)
    expect(screen.getByText('Liste güncel değil. Son güncelleme: 20 Ara 2026 10:30')).toBeInTheDocument()
    expect(screen.getByRole('table')).toHaveTextContent('Ofis-PC')
  })

  it('says the last data time is unknown when stale data has no source time', () => {
    render(<DataTable {...base} staleData={{ lastDataAt: null }} />)
    expect(screen.getByText('Liste güncel değil. Son güncelleme zamanı bilinmiyor.')).toBeInTheDocument()
    expect(screen.getByRole('table')).toHaveTextContent('Ofis-PC')
  })

  it('says only some server lists are out of date when the stale data is partial', () => {
    render(<DataTable {...base} staleData={{ lastDataAt: '2026-12-20T10:30:00Z', partial: true }} />)
    expect(screen.getByText('Bazı sunucuların listesi güncel değil. En eski güncelleme: 20 Ara 2026 10:30')).toBeInTheDocument()
    expect(screen.getByRole('table')).toHaveTextContent('Ofis-PC')
  })

  it('says the update time is unknown when partial stale data has no source time', () => {
    render(<DataTable {...base} staleData={{ lastDataAt: null, partial: true }} />)
    expect(screen.getByText('Bazı sunucuların listesi güncel değil. Son güncelleme zamanı bilinmiyor.')).toBeInTheDocument()
  })

  it('does not treat a refetch as stale', () => {
    render(<DataTable {...base} isFetching />)
    expect(screen.queryByText(/güncel değil/)).toBeNull()
    expect(screen.getByRole('table')).toHaveTextContent('Ofis-PC')
  })

  it('keeps stale distinct from loading, empty and no results', () => {
    const { rerender } = render(<DataTable {...base} isPending />)
    expect(screen.queryByText(/güncel değil/)).toBeNull()
    rerender(<DataTable {...base} rows={[]} />)
    expect(screen.getByText('Bilgisayar yok.')).toBeInTheDocument()
    expect(screen.queryByText(/güncel değil/)).toBeNull()
    rerender(<DataTable {...base} rows={[]} filtering />)
    expect(screen.getByText('Filtrelere uygun kayıt bulunamadı.')).toBeInTheDocument()
    expect(screen.queryByText(/güncel değil/)).toBeNull()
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

  it('does not clamp against a total from a previous request', () => {
    const onPageChange = vi.fn()
    render(<DataTable {...base} isFetching pagination={{ page: 2, pageSize: 2, totalCount: 1, onPageChange }} />)
    expect(onPageChange).not.toHaveBeenCalled()
  })

  it('does not clamp after an error that kept the old rows', () => {
    const onPageChange = vi.fn()
    render(<DataTable {...base} error={new Error('boom')} onRetry={vi.fn()} pagination={{ page: 2, pageSize: 2, totalCount: 1, onPageChange }} />)
    expect(onPageChange).not.toHaveBeenCalled()
  })

  it('clamps to the last page once the total belongs to the shown request', () => {
    const onPageChange = vi.fn()
    const { rerender } = render(<DataTable {...base} isFetching pagination={{ page: 2, pageSize: 2, totalCount: 1, onPageChange }} />)
    expect(onPageChange).not.toHaveBeenCalled()
    rerender(<DataTable {...base} pagination={{ page: 2, pageSize: 2, totalCount: 1, onPageChange }} />)
    expect(onPageChange).toHaveBeenCalledWith(1, { replace: true })
  })

  it('keeps the pager, with both page buttons disabled, when there are no records', () => {
    render(<DataTable {...base} rows={[]} pagination={{ page: 1, pageSize: 2, totalCount: 0, onPageChange: vi.fn() }} />)
    expect(screen.getByRole('navigation')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Önceki' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Sonraki' })).toBeDisabled()
  })
})

describe('DataTable toolbar and filters', () => {
  it('renders one compact toolbar with search, a faceted filter with its count, and a clear action', async () => {
    const clear = vi.fn()
    const onChange = vi.fn()
    render(<DataTable {...base} toolbar={{
      search: { value: '', onChange: vi.fn(), label: 'Ara' },
      facets: [{ key: 'status', label: 'Durum', value: 'online', onChange, options: [{ value: '', label: 'Tümü', count: 3 }, { value: 'online', label: 'Çevrimiçi', count: 2 }] }],
      extra: <button type="button">Çalışma alanı</button>,
      onClear: clear,
    }} />)
    expect(screen.getByRole('button', { name: 'Çalışma alanı' })).toBeInTheDocument()
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /Durum: Çevrimiçi/ }))
    expect(screen.getByRole('button', { name: /Tümü/ })).toHaveTextContent('3')
    await userEvent.click(screen.getByRole('button', { name: /Çevrimdışı|Tümü/ }))
    expect(onChange).toHaveBeenCalledWith('')
    await userEvent.keyboard('{Escape}')
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(clear).toHaveBeenCalled()
  })

  it('keeps search, facet, sorting and paging together and every choice reversible', async () => {
    const onSearch = vi.fn()
    const onFacet = vi.fn()
    const onSort = vi.fn()
    const onPage = vi.fn()
    const onPageSize = vi.fn()
    const clear = vi.fn()
    render(<DataTable {...base}
      sort={{ key: 'name', direction: 'asc', first: { name: 'asc' }, onChange: onSort }}
      toolbar={{ search: { value: 'ofis', onChange: onSearch, label: 'Ara' }, facets: [{ key: 'status', label: 'Durum', value: 'online', onChange: onFacet, options: [{ value: '', label: 'Tümü' }, { value: 'online', label: 'Çevrimiçi' }] }], onClear: clear }}
      pagination={{ page: 2, pageSize: 10, totalCount: 30, onPageChange: onPage, pageSizeOptions: [10, 25], onPageSizeChange: onPageSize }} />)
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toHaveValue('ofis')
    expect(screen.getByRole('button', { name: /Durum: Çevrimiçi/ })).toBeInTheDocument()
    expect(screen.getByRole('columnheader', { name: 'Ad' })).toHaveAttribute('aria-sort', 'ascending')
    expect(screen.getByRole('button', { name: '2. sayfa' })).toHaveAttribute('aria-current', 'page')
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(onPage).toHaveBeenCalledWith(3)
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '25' }))
    expect(onPageSize).toHaveBeenCalledWith(25)
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(clear).toHaveBeenCalled()
  })

  it('hides a low-priority column by default below 1280 but keeps it in the column chooser', async () => {
    setViewportWidth(1024)
    const many: Column<Pc>[] = [
      { key: 'name', header: 'Ad', render: pc => pc.name },
      { key: 'city', header: 'Şehir', hideBelowWide: true, render: () => 'Ankara' },
    ]
    const first = render(<DataTable {...base} columns={many} />)
    expect(screen.queryByRole('columnheader', { name: 'Şehir' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sütunlar' }))
    expect(screen.getByRole('checkbox', { name: 'Şehir' })).not.toBeChecked()
    await userEvent.click(screen.getByRole('checkbox', { name: 'Şehir' }))
    expect(screen.getByRole('columnheader', { name: 'Şehir' })).toBeInTheDocument()
    first.unmount()
    setViewportWidth(1440)
    render(<DataTable {...base} columns={many} />)
    expect(screen.getByRole('columnheader', { name: 'Şehir' })).toBeInTheDocument()
  })

  it('shows the clear action for a filter held outside the toolbar facets', async () => {
    const clear = vi.fn()
    render(<DataTable {...base} toolbar={{ active: true, onClear: clear }} />)
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(clear).toHaveBeenCalled()
  })

  it('says the filters matched nothing, with clear, instead of the empty message', async () => {
    const clear = vi.fn()
    render(<DataTable {...base} rows={[]} filtering noResultsMessage="Sonuç yok." onClearFilters={clear} />)
    expect(screen.getByText('Sonuç yok.')).toBeInTheDocument()
    expect(screen.queryByText('Bilgisayar yok.')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(clear).toHaveBeenCalled()
  })

  it('hides and shows columns from the column chooser', async () => {
    const many: Column<Pc>[] = [
      { key: 'name', header: 'Ad', render: pc => pc.name },
      { key: 'city', header: 'Şehir', render: () => 'Ankara' },
      { key: 'team', header: 'Takım', render: () => 'Depo' },
    ]
    render(<DataTable {...base} columns={many} />)
    expect(screen.getByRole('columnheader', { name: 'Şehir' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sütunlar' }))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Şehir' }))
    expect(screen.queryByRole('columnheader', { name: 'Şehir' })).not.toBeInTheDocument()
  })
})

describe('DataTable rows', () => {
  function Selectable() {
    const [selected, setSelected] = useState<string[]>([])
    return <DataTable {...base} selection={{ selected, onChange: setSelected, actions: <button type="button">Toplu işlem</button> }} />
  }

  it('selects rows, shows bulk actions and clears the selection', async () => {
    render(<Selectable />)
    await userEvent.click(screen.getAllByRole('checkbox', { name: 'Satırı seç' })[0]!)
    expect(screen.getByRole('region', { name: 'Seçilenler' })).toHaveTextContent('1 seçildi')
    expect(screen.getByRole('button', { name: 'Toplu işlem' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('checkbox', { name: 'Sayfadaki tüm satırları seç' }))
    expect(screen.getByRole('region', { name: 'Seçilenler' })).toHaveTextContent('2 seçildi')
    await userEvent.click(screen.getByRole('button', { name: 'Seçimi temizle' }))
    expect(screen.queryByRole('region', { name: 'Seçilenler' })).not.toBeInTheDocument()
  })

  it('opens technical details from the row menu in a side panel with unwrapped copyable values', async () => {
    render(<DataTable {...base} rowActions={() => <button type="button">Aç</button>} details={pc => [{ label: 'Sunucu', value: `sunucu-${pc.id}` }]} />)
    await userEvent.click(screen.getAllByRole('button', { name: /İşlemler/ })[0]!)
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const panel = await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })
    expect(within(panel).getByText('sunucu-1')).toHaveClass('whitespace-nowrap')
    expect(within(panel).getByRole('button', { name: 'Sunucu kopyala' })).toBeInTheDocument()
    await userEvent.click(within(panel).getAllByRole('button', { name: 'Kapat' })[0]!)
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('hides mutation actions on a small screen but keeps technical details', async () => {
    setViewport(false)
    render(<DataTable {...base} rowActions={() => <button type="button">Sil</button>} details={() => [{ label: 'Kimlik', value: 'x' }]} />)
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Teknik ayrıntılar' })).toHaveLength(2)
  })

  it('keeps the rows on screen while refetching', () => {
    render(<DataTable {...base} isFetching />)
    expect(screen.getByRole('table')).toBeInTheDocument()
    expect(screen.getByText('Ofis-PC')).toBeInTheDocument()
    expect(screen.getByRole('status')).toHaveTextContent('Güncelleniyor…')
  })

  it('right-aligns numeric columns with tabular numerals', () => {
    const numeric: Column<Pc>[] = [{ key: 'name', header: 'Boyut', numeric: true, render: pc => pc.name }]
    render(<DataTable {...base} columns={numeric} />)
    expect(screen.getByRole('columnheader', { name: 'Boyut' })).toHaveClass('text-right')
    expect(screen.getAllByRole('cell')[0]).toHaveClass('text-right', 'tabular-nums')
  })

  it('changes the page size from the pagination footer', async () => {
    const onPageSizeChange = vi.fn()
    render(<DataTable {...base} pagination={{ page: 1, pageSize: 25, totalCount: 40, onPageChange: vi.fn(), pageSizeOptions: [10, 25, 50], onPageSizeChange }} />)
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    expect(onPageSizeChange).toHaveBeenCalledWith(50)
  })
})

describe('DataTable toolbar resilience', () => {
  const many: Column<Pc>[] = [
    { key: 'name', header: 'Ad', render: pc => pc.name },
    { key: 'city', header: 'Şehir', render: () => 'Ankara' },
    { key: 'team', header: 'Takım', render: () => 'Depo' },
  ]

  it('keeps the column chooser and restores a column after hiding down to one', async () => {
    setViewport(true)
    render(<DataTable {...base} columns={many} />)
    await userEvent.click(screen.getByRole('button', { name: 'Sütunlar' }))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Şehir' }))
    await userEvent.click(screen.getByRole('checkbox', { name: 'Takım' }))
    expect(screen.getByRole('button', { name: 'Sütunlar' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('checkbox', { name: 'Şehir' }))
    expect(screen.getByRole('columnheader', { name: 'Şehir' })).toBeInTheDocument()
  })

  it('keeps every toolbar control and the pager at zero results', async () => {
    setViewport(true)
    const clear = vi.fn()
    render(<DataTable {...base} columns={many} rows={[]} filtering onClearFilters={clear} toolbar={{
      search: { value: 'abc', onChange: vi.fn(), label: 'Ara' },
      facets: [{ key: 'status', label: 'Durum', value: 'online', onChange: vi.fn(), options: [{ value: '', label: 'Tümü' }, { value: 'online', label: 'Çevrimiçi' }] }],
      extra: <button type="button">Aralık</button>,
      onClear: clear,
    }} pagination={{ page: 1, pageSize: 25, totalCount: 0, onPageChange: vi.fn(), pageSizeOptions: [10, 25], onPageSizeChange: vi.fn() }} />)
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Durum/ })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Aralık' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Sütunlar' })).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Sayfa boyutu' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(clear).toHaveBeenCalled()
  })

  it('clears a chosen facet and keeps every control', async () => {
    setViewport(true)
    function FilterHost() {
      const [value, setValue] = useState('online')
      return <DataTable {...base} columns={many} rows={[]} filtering toolbar={{
        facets: [{ key: 'status', label: 'Durum', value, onChange: setValue, options: [{ value: '', label: 'Tümü' }, { value: 'online', label: 'Çevrimiçi' }] }],
        onClear: () => setValue(''),
      }} />
    }
    render(<FilterHost />)
    await userEvent.click(screen.getByRole('button', { name: /Durum: Çevrimiçi/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Tümü' }))
    expect(screen.getByRole('button', { name: 'Durum' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Sütunlar' })).toBeInTheDocument()
  })

  it('changes the page size and back without losing the active filters', async () => {
    setViewport(true)
    function PagedHost() {
      const [size, setSize] = useState(25)
      return <DataTable {...base} toolbar={{
        search: { value: 'abc', onChange: vi.fn(), label: 'Ara' },
        facets: [{ key: 'status', label: 'Durum', value: 'online', onChange: vi.fn(), options: [{ value: '', label: 'Tümü' }, { value: 'online', label: 'Çevrimiçi' }] }],
        onClear: vi.fn(),
      }} pagination={{ page: 1, pageSize: size, totalCount: 40, onPageChange: vi.fn(), pageSizeOptions: [10, 25, 50], onPageSizeChange: setSize }} />
    }
    render(<PagedHost />)
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toHaveValue('abc')
    expect(screen.getByRole('button', { name: /Durum: Çevrimiçi/ })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '25' }))
    expect(screen.getByRole('searchbox', { name: 'Ara' })).toHaveValue('abc')
    expect(screen.getByRole('button', { name: /Durum: Çevrimiçi/ })).toBeInTheDocument()
  })

  it('keeps the pager and toolbar usable from several pages down to zero results', () => {
    setViewport(true)
    const toolbar = { active: true, onClear: vi.fn(), facets: [{ key: 'status', label: 'Durum', value: 'online', onChange: vi.fn(), options: [{ value: '', label: 'Tümü' }, { value: 'online', label: 'Çevrimiçi' }] }] }
    const pagination = { onPageChange: vi.fn(), pageSizeOptions: [10, 25, 50], onPageSizeChange: vi.fn() }
    const { rerender } = render(<DataTable {...base} toolbar={toolbar} pagination={{ ...pagination, page: 3, pageSize: 2, totalCount: 6 }} />)
    expect(screen.getByRole('navigation')).toBeInTheDocument()
    rerender(<DataTable {...base} toolbar={toolbar} pagination={{ ...pagination, page: 1, pageSize: 2, totalCount: 2 }} />)
    expect(screen.getByRole('button', { name: 'Sonraki' })).toBeDisabled()
    rerender(<DataTable {...base} rows={[]} toolbar={toolbar} pagination={{ ...pagination, page: 1, pageSize: 2, totalCount: 0 }} />)
    expect(screen.getByRole('navigation')).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Sayfa boyutu' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /Durum/ })).toBeInTheDocument()
  })

  it('stays read-only at a phone width', () => {
    setViewport(false)
    render(<DataTable {...base} toolbar={{
      search: { value: '', onChange: vi.fn(), label: 'Ara' },
      facets: [{ key: 'status', label: 'Durum', value: '', onChange: vi.fn(), options: [{ value: '', label: 'Tümü' }] }],
      onClear: vi.fn(),
    }} />)
    expect(screen.queryByRole('searchbox')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Sütunlar' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Durum/ })).not.toBeInTheDocument()
    expect(screen.getByRole('list', { name: 'Bilgisayarlar' })).toBeInTheDocument()
  })
})
