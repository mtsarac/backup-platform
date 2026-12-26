import { render } from '@/test/render'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import { makeDatabase, makeDetail } from './test-fixtures'
import { DatabaseTable } from './database-table'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))

const many = makeDetail({ databases: Array.from({ length: 12 }, (_, index) => makeDatabase({ name: `DB-${String(index + 1).padStart(2, '0')}` })) })
const rowNames = () => within(screen.getByRole('table')).getAllByRole('row').slice(1).map(row => row.textContent ?? '')

describe('DatabaseTable', () => {
  it('searches by name', async () => {
    setViewport(true)
    render(<DatabaseTable instance={many} />)
    await userEvent.type(screen.getByRole('searchbox', { name: 'Veritabanı ara' }), 'DB-03')
    await waitFor(() => expect(rowNames()).toHaveLength(1))
    expect(rowNames()[0]).toContain('DB-03')
  })

  it('folds Turkish letters in search', async () => {
    setViewport(true)
    render(<DatabaseTable instance={makeDetail({ databases: [makeDatabase({ name: 'Işıl' }), makeDatabase({ name: 'Depo' })] })} />)
    await userEvent.type(screen.getByRole('searchbox', { name: 'Veritabanı ara' }), 'ISIL')
    await waitFor(() => expect(rowNames()).toHaveLength(1))
    expect(rowNames()[0]).toContain('Işıl')
  })

  it('sorts by the chosen column', async () => {
    setViewport(true)
    render(<DatabaseTable instance={many} />)
    expect(rowNames()[0]).toContain('DB-01')
    await userEvent.click(screen.getByRole('button', { name: 'Veritabanı' }))
    await waitFor(() => expect(rowNames()[0]).toContain('DB-12'))
  })

  it('filters by availability', async () => {
    setViewport(true)
    render(<DatabaseTable instance={makeDetail({ databases: [makeDatabase({ name: 'ERP' }), makeDatabase({ name: 'master', isSystem: true })] })} />)
    await userEvent.click(screen.getAllByRole('button', { name: /^Durum$/ })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: 'Yedeklenemez' }))
    await waitFor(() => expect(rowNames()).toHaveLength(1))
    expect(rowNames()[0]).toContain('master')
  })

  it('paginates the rows', async () => {
    setViewport(true)
    render(<DatabaseTable instance={many} />)
    expect(screen.getByText('1-10 / 12 kayıt')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(await screen.findByText('11-12 / 12 kayıt')).toBeInTheDocument()
  })

  it('shows the last data time and keeps the rows when the backend reports a stale list', () => {
    setViewport(true)
    render(<DatabaseTable instance={makeDetail({ access: 'CredentialsRequired', databasesCheckedAt: '2026-12-20T10:30:00Z', databases: [makeDatabase({ name: 'ERP' })] })} />)
    expect(screen.getByText('Liste güncel değil. Son güncelleme: 20 Ara 2026 10:30')).toBeInTheDocument()
    expect(screen.getByRole('table')).toHaveTextContent('ERP')
  })

  it('says the last data time is unknown when a stale list has no check time', () => {
    setViewport(true)
    render(<DatabaseTable instance={makeDetail({ access: 'CredentialsRequired', databasesCheckedAt: null, databases: [makeDatabase({ name: 'ERP' })] })} />)
    expect(screen.getByText('Liste güncel değil. Son güncelleme zamanı bilinmiyor.')).toBeInTheDocument()
  })

  it('keeps the search and clears it when no database matches', async () => {
    setViewport(true)
    render(<DatabaseTable instance={many} />)
    await userEvent.type(screen.getByRole('searchbox', { name: 'Veritabanı ara' }), 'NO-SUCH-DB')
    expect(await screen.findByText('Filtrelere uygun veritabanı bulunamadı.')).toBeInTheDocument()
    expect(screen.getByRole('searchbox', { name: 'Veritabanı ara' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(await screen.findByRole('table')).toHaveTextContent('DB-01')
  })

  it('has no axe violations on a stale list', async () => {
    setViewport(true)
    render(<DatabaseTable instance={makeDetail({ access: 'CredentialsRequired', databasesCheckedAt: '2026-12-20T10:30:00Z', databases: [makeDatabase({ name: 'ERP' })] })} />)
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('has no axe violations', async () => {
    setViewport(true)
    render(<DatabaseTable instance={many} />)
    expect(await axeViolations(document.body)).toEqual([])
  })
})
