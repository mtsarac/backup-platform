import { afterEach, describe, expect, it, vi } from 'vitest'
import { render, screen, within } from '@testing-library/react'
import { setViewport } from '@/test/viewport'
import { DataList, type Column } from './data-list'

interface Job { id: string; name: string; status: string; database: string; agent: string; schedule: string; encryption: string }

const jobs: Job[] = [
  { id: '1', name: 'Muhasebe', status: 'Başarılı', database: 'accounting', agent: 'Ofis-PC', schedule: '0 2 * * *', encryption: 'Açık' },
  { id: '2', name: 'Stok', status: 'Başarısız', database: 'stock', agent: 'Depo-PC', schedule: '0 3 * * *', encryption: 'Kapalı' },
]

const columns: Column<Job>[] = [
  { key: 'name', header: 'İş adı', render: job => job.name },
  { key: 'status', header: 'Durum', card: 'status', render: job => <span>{job.status}</span> },
  { key: 'database', header: 'Veritabanı', render: job => job.database },
  { key: 'agent', header: 'Bilgisayar', render: job => job.agent },
  { key: 'schedule', header: 'Zamanlama', render: job => job.schedule },
  { key: 'encryption', header: 'Şifreleme', card: 'hidden', render: job => job.encryption },
  { key: 'actions', header: 'İşlemler', card: 'actions', render: job => <button>{`Çalıştır ${job.name}`}</button> },
]

describe('DataList', () => {
  it('is a table on a large screen', () => {
    setViewport(true)
    render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    expect(screen.getByRole('table')).toBeInTheDocument()
    expect(screen.getAllByRole('columnheader').map(header => header.textContent)).toContain('Şifreleme')
  })

  it('shows the grey header row and visible actions heading on a large screen', () => {
    setViewport(true)
    render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    const actionHeader = screen.getByRole('columnheader', { name: 'İşlemler' })
    expect(actionHeader).toHaveClass('bg-muted')
    expect(actionHeader.closest('tr')).toHaveClass('bg-muted')
    expect(actionHeader.querySelector('.sr-only')).toBeNull()
  })

  it('lets unbroken long values in wrap columns break anywhere so the table cannot overflow', () => {
    setViewport(true)
    const long = 'e2e.s2.e2e-s2-settings-8p5r4@example.test'
    render(<DataList rows={[{ ...jobs[0]!, name: long }]} columns={[{ ...columns[0]!, wrap: true }]} keyExtractor={job => job.id} emptyMessage="" />)
    expect(screen.getByRole('cell', { name: long }).className).toContain('[overflow-wrap:anywhere]')
  })

  it('is a table when the browser cannot report its width', () => {
    render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    expect(screen.getByRole('table')).toBeInTheDocument()
  })

  it('becomes cards on a narrow screen with the title, status, key fields and actions', () => {
    setViewport(false)
    render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    expect(screen.queryByRole('table')).not.toBeInTheDocument()
    const cards = screen.getAllByRole('listitem')
    expect(cards).toHaveLength(2)
    const first = within(cards[0]!)
    expect(first.getByRole('heading', { name: 'Muhasebe' })).toBeInTheDocument()
    expect(first.getByText('Başarılı')).toBeInTheDocument()
    expect(first.getByText('accounting')).toBeInTheDocument()
    expect(first.getByText('Ofis-PC')).toBeInTheDocument()
    expect(first.getByText('0 2 * * *')).toBeInTheDocument()
    expect(first.getByRole('button', { name: 'Çalıştır Muhasebe' })).toBeInTheDocument()
  })

  it('labels each card field with its column header', () => {
    setViewport(false)
    render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    const first = within(screen.getAllByRole('listitem')[0]!)
    expect(first.getByText('Veritabanı').nextElementSibling).toHaveTextContent('accounting')
  })

  it('keeps the first three fields visible and puts remaining fields into an accessible details section', () => {
    setViewport(false)
    const many: Column<Job>[] = [...columns.slice(0, 5), { key: 'extra', header: 'Fazladan', render: () => 'ekstra değer' }, { key: 'extra2', header: 'Daha fazla', render: () => 'ikinci değer' }]
    render(<DataList rows={jobs} columns={many} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    const first = within(screen.getAllByRole('listitem')[0]!)
    expect(first.getAllByRole('term')).toHaveLength(5)
    expect(first.getByText('Fazladan')).toBeInTheDocument()
    expect(first.getByText('ekstra değer')).toBeInTheDocument()
    expect(first.getByText(/Diğer detaylar/)).toBeInTheDocument()
  })

  it('shows a lone extra field instead of hiding it in a disclosure', () => {
    setViewport(false)
    const one: Column<Job>[] = [...columns.slice(0, 5), { key: 'extra', header: 'Fazladan', render: () => 'ekstra değer' }]
    render(<DataList rows={jobs} columns={one} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    const first = within(screen.getAllByRole('listitem')[0]!)
    expect(first.getByText('ekstra değer')).toBeInTheDocument()
    expect(first.queryByText(/Diğer detaylar/)).not.toBeInTheDocument()
  })

  it('leaves columns marked hidden out of cards', () => {
    setViewport(false)
    render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
    expect(screen.queryByText('Açık')).not.toBeInTheDocument()
  })

  it('says why it is empty in both layouts', () => {
    for (const large of [true, false]) {
      setViewport(large)
      const { unmount } = render(<DataList rows={[]} columns={columns} keyExtractor={job => job.id} emptyMessage="Hiç iş yok." />)
      expect(screen.getByText('Hiç iş yok.')).toBeInTheDocument()
      unmount()
    }
  })

  describe('sideways scroll hint', () => {
    const hint = 'Diğer sütunlar için sağa kaydırın'
    const layout = (scrollWidth: number, clientWidth: number) => {
      vi.spyOn(Element.prototype, 'scrollWidth', 'get').mockReturnValue(scrollWidth)
      vi.spyOn(Element.prototype, 'clientWidth', 'get').mockReturnValue(clientWidth)
    }
    afterEach(() => vi.restoreAllMocks())

    it('is hidden while every column fits', () => {
      setViewport(true)
      layout(800, 800)
      render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="" />)
      expect(screen.queryByText(hint)).not.toBeInTheDocument()
    })

    it('shows only when columns really hide behind the right edge', () => {
      setViewport(true)
      layout(1200, 800)
      render(<DataList rows={jobs} columns={columns} keyExtractor={job => job.id} emptyMessage="" />)
      expect(screen.getByText(hint)).toBeInTheDocument()
    })
  })
})
