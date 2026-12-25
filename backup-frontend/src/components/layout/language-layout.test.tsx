import { act, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { changeLanguage } from '@/lib/i18n/runtime'
import { PageHeader } from '@/components/ui/page-header'
import { RouteTabs, Tabs } from '@/components/ui/tabs'
import { DataTable } from '@/components/data/data-table'
import { Sidebar } from './sidebar'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ ...access, tenant: { tenantId: 'tenant-a', name: 'Acme' } }) }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { role: 'UserAdmin', displayName: 'Ada' }, tenants: [{ tenantId: 'tenant-a', name: 'Acme' }], logout: vi.fn() }) }))
vi.mock('@/features/backup-jobs/api', () => ({ getBackupJobs: vi.fn().mockResolvedValue([]) }))
vi.mock('@/hooks/use-theme', () => ({ useTheme: () => ({ theme: 'system', resolvedTheme: 'light', setTheme: vi.fn(), toggleTheme: vi.fn() }) }))

beforeEach(() => changeLanguage('tr'))

const bothLanguages = (assert: () => void) => {
  assert()
  act(() => changeLanguage('en'))
  assert()
}

describe('shared layout stays the same when the language changes', () => {
  it('wraps the page header description and keeps its actions out of the title flow', () => {
    render(<MemoryRouter><PageHeader title="Yedeklemeler" description="Yedekleme ve geri yükleme geçmişi." actions={<button type="button">Eylem</button>} /></MemoryRouter>)
    bothLanguages(() => {
      expect(screen.getByText(/Yedekleme ve geri|Backup and restore/)).toHaveClass('break-words')
      expect(screen.getByRole('button', { name: /Eylem|Action/ }).parentElement).toHaveClass('shrink-0')
    })
  })

  it('keeps every tab at its natural width with a stable, truncating label', () => {
    render(<MemoryRouter initialEntries={['/hub']}><RouteTabs label="Bölümler" items={[{ to: '/hub', label: 'Birinci', end: true }, { to: '/hub/two', label: 'İkinci' }]} /></MemoryRouter>)
    bothLanguages(() => {
      for (const link of within(screen.getByRole('navigation')).getAllByRole('link')) {
        expect(link.parentElement).toHaveClass('shrink-0')
        expect(link.parentElement).not.toHaveClass('flex-1')
        expect(link.querySelector('[data-slot="stable-text"]')).not.toBeNull()
      }
    })
  })

  it('keeps every button tab at its natural width with a stable, truncating label', () => {
    render(<Tabs idPrefix="t" label="Bölümler" value="one" onChange={vi.fn()} items={[{ value: 'one', label: 'Birinci' }, { value: 'two', label: 'İkinci' }]} />)
    bothLanguages(() => {
      for (const tab of screen.getAllByRole('tab')) {
        expect(tab).not.toHaveClass('flex-1')
        expect(tab.querySelector('[data-slot="stable-text"]')).not.toBeNull()
      }
    })
  })

  it('keeps the table columns fixed and the toolbar controls at a stable width', () => {
    render(<DataTable exception="few-rows-one-field" rows={[{ id: '1', name: 'sunucu' }]} columns={[{ key: 'name', header: 'Ad', sortable: true, render: row => row.name }]} keyExtractor={row => row.id} caption="Sunucular" emptyMessage="Yok." sort={{ key: 'name', direction: 'asc', first: { name: 'asc' }, onChange: vi.fn() }} toolbar={{ facets: [{ key: 'status', label: 'Durum', value: '', options: [{ value: '', label: 'Tümü' }], onChange: vi.fn() }] }} />)
    bothLanguages(() => {
      expect(screen.getByRole('table')).toHaveClass('table-fixed')
      expect(screen.getByRole('button', { name: /Durum|Status/ })).toHaveClass('w-48', 'text-left')
      expect(screen.getByRole('columnheader', { name: /Ad|Name/ }).querySelector('.truncate')).not.toBeNull()
    })
  })
  it('anchors the clear-filters button to the right-hand toolbar cluster', () => {
    render(<DataTable exception="few-rows-one-field" rows={[{ id: '1', name: 'sunucu' }]} columns={[{ key: 'name', header: 'Ad', render: row => row.name }]} keyExtractor={row => row.id} caption="Sunucular" emptyMessage="Yok."
      toolbar={{ search: { value: 'su', onChange: vi.fn(), label: 'Ara', placeholder: 'Ad' }, facets: [{ key: 'status', label: 'Durum', value: 'online', options: [{ value: 'online', label: 'Çevrimiçi' }], onChange: vi.fn() }], onClear: vi.fn() }} />)
    bothLanguages(() => {
      const clear = screen.getByRole('button', { name: /Filtreleri temizle|Clear filters/ })
      expect(clear.parentElement).toHaveClass('ms-auto')
    })
  })

  it('keeps every sidebar item full width with a truncating label', () => {
    render(<MemoryRouter><Sidebar /></MemoryRouter>)
    bothLanguages(() => {
      const nav = screen.getAllByRole('navigation')[0]!
      for (const link of within(nav).getAllByRole('link')) {
        expect(link).toHaveClass('w-full')
        expect(link.querySelector('.truncate')).not.toBeNull()
      }
      expect(screen.getByText(/backup-platform/).closest('.truncate')).not.toBeNull()
    })
  })
})
