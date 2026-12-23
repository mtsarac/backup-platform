import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as storageApi from '@/features/platform/storage/api'
import { renderPlatform } from '@/features/platform/test-utils'
import { setViewport } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { actionName } from '@/lib/accessible-name'
import { PlatformStorageAreasPage } from './platform-storage-areas-page'

vi.mock('@/features/platform/storage/api')

const source: storageApi.StorageArea = {
  id: 'area-source', name: 'Kaynak Alan', rootDirectory: '/srv/source', volumeIdentity: 'vol-1', reservedFreeBytes: 0,
  enabled: true, mountCheckRequired: false, mountSource: null, createdAt: '2026-10-01T09:00:00Z', updatedAt: '2026-10-01T09:00:00Z',
  workspaceCount: 2, serving: true,
  capacity: { totalBytes: 1000, usedBytes: 100, freeBytes: 900, allocatableBytes: 800, status: 'ok', available: true, unavailableReason: null, diagnostic: null },
}
const target: storageApi.StorageArea = {
  ...source, id: 'area-target', name: 'Hedef Alan', rootDirectory: '/srv/target', volumeIdentity: 'vol-2', workspaceCount: 0,
}

function mount() {
  return renderPlatform(<PlatformStorageAreasPage />, { path: '/platform/storage/areas', route: '/platform/storage/areas' })
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [source, target] })
  vi.mocked(storageApi.getAreaWorkspaces).mockImplementation(async (areaId) => ({
    items: areaId === source.id ? [{ id: 'tenant-a', name: 'Acme A.Ş.' }, { id: 'tenant-b', name: 'Beta Ltd.' }] : [],
  }))
})

describe('platform storage areas', () => {
  it('lists workspaces under their storage area and opens the move dialog from a row action', async () => {
    setViewport(true)
    const { container } = mount()

    expect(await screen.findByText('Acme A.Ş.')).toBeInTheDocument()
    expect(screen.getByText('Beta Ltd.')).toBeInTheDocument()
    expect(screen.getAllByText('Kaynak Alan').length).toBeGreaterThan(0)
    const row = screen.getByText('Acme A.Ş.').closest('tr') as HTMLElement
    await userEvent.click(within(row).getByRole('button', { name: actionName('İşlemler', 'Acme A.Ş.') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Taşı' }))

    expect(await screen.findByRole('dialog')).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Çalışma alanını taşı' })).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('searches, filters, sorts and paginates the area workspaces', async () => {
    setViewport(true)
    mount()

    await screen.findByText('Acme A.Ş.')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Çalışma alanı ara' }), 'Beta{Enter}')
    expect(screen.queryByText('Acme A.Ş.')).not.toBeInTheDocument()
    expect(screen.getByText('Beta Ltd.')).toBeInTheDocument()

    await userEvent.clear(screen.getByRole('searchbox', { name: 'Çalışma alanı ara' }))
    await userEvent.click(screen.getByRole('button', { name: /^Depolama alanı/, expanded: false }))
    await userEvent.click(await screen.findByRole('button', { name: /Hedef Alan/ }))
    expect(await screen.findByText('Aramaya uygun çalışma alanı bulunamadı.')).toBeInTheDocument()

    await userEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    const table = await screen.findByRole('table', { name: 'Depolama alanı çalışma alanları' })
    await userEvent.click(within(table).getByRole('button', { name: 'Çalışma alanı' }))
    expect(within(table).getAllByRole('row').slice(1).map((row) => within(row).getAllByRole('cell')[0]!.textContent))
      .toEqual(['Beta Ltd.', 'Acme A.Ş.'])
    expect(screen.getByRole('navigation', { name: 'Sayfalama' })).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Sayfa boyutu' })).toBeInTheDocument()
  })

  it('folds Turkish letters in search', async () => {
    setViewport(true)
    vi.mocked(storageApi.getAreaWorkspaces).mockImplementation(async (areaId) => ({
      items: areaId === source.id ? [{ id: 'tenant-a', name: 'Işık' }, { id: 'tenant-b', name: 'Beta Ltd.' }] : [],
    }))
    mount()
    await screen.findByText('Işık')
    await userEvent.type(screen.getByRole('searchbox', { name: 'Çalışma alanı ara' }), 'ISIK{Enter}')
    expect(screen.queryByText('Beta Ltd.')).not.toBeInTheDocument()
    expect(screen.getByText('Işık')).toBeInTheDocument()
  })

  it('hides the row action on small screens', async () => {
    setViewport(false)
    mount()

    expect(await screen.findByText('Acme A.Ş.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
  })

  it('shows the empty state when no workspace is bound', async () => {
    vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [] })
    mount()

    expect(await screen.findByText('Depolama alanında çalışma alanı yok.')).toBeInTheDocument()
  })
})
