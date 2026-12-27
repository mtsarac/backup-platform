import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '@/lib/api/client'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as storageApi from '@/features/platform/storage/api'
import { renderPlatform } from '@/features/platform/test-utils'
import { setViewport } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { actionName } from '@/lib/accessible-name'
import { formatDateTime, formatGigabytes } from '@/lib/format'
import { changeLanguage } from '@/lib/i18n/runtime'
import { PlatformStorageAreasPage } from './platform-storage-areas-page'

vi.mock('@/features/platform/storage/api')

function area(overrides: Partial<storageApi.StorageArea> = {}): storageApi.StorageArea {
  return {
    id: 'area-1', name: 'Kaynak Alan', rootDirectory: '/srv/kaynak', volumeIdentity: 'vol-1', reservedFreeBytes: 0,
    enabled: true, mountCheckRequired: false, mountSource: null, createdAt: '2026-10-01T09:00:00Z', updatedAt: '2026-10-01T09:00:00Z',
    workspaceCount: 2, serving: true, lastCheckedAt: '2026-12-24T10:30:00Z',
    capacity: { totalBytes: 1000, usedBytes: 100, freeBytes: 900, allocatableBytes: 800, status: 'Available', available: true, unavailableReason: null, diagnostic: null },
    ...overrides,
  }
}

const healthy = area()
const shared = area({
  id: 'area-2', name: 'Ortak Alan', rootDirectory: '/srv/ortak', volumeIdentity: 'vol-1', workspaceCount: 3,
  capacity: { totalBytes: 2000, usedBytes: 1600, freeBytes: 400, allocatableBytes: 200, status: 'Warning', available: true, unavailableReason: null, diagnostic: null },
})
const unreachable = area({
  id: 'area-unreachable', name: 'Asılı Alan', rootDirectory: '/mnt/asili', volumeIdentity: 'unknown:area-unreachable',
  workspaceCount: 1, serving: false, lastCheckedAt: '2026-12-24T10:31:00Z',
  capacity: { totalBytes: null, usedBytes: null, freeBytes: null, allocatableBytes: 0, status: 'CapacityUnavailable', available: false, unavailableReason: 'probe_timeout', diagnostic: null },
})

const areas = [healthy, shared, unreachable]

function mount(path = '/platform/storage/areas') {
  return renderPlatform(<PlatformStorageAreasPage />, { path, route: '/platform/storage/areas' })
}

beforeEach(() => {
  setViewport(true)
  vi.resetAllMocks()
  changeLanguage('tr')
  vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: areas })
  vi.mocked(storageApi.getMountedStorageFolders).mockResolvedValue({
    items: [
      { path: '/srv/yeni', mountSource: '/dev/sdb1', totalBytes: 2_000_000_000, freeBytes: 1_500_000_000, usable: true, unusableReason: null, usedByAreaId: null },
    ],
  })
  vi.mocked(storageApi.getAreaWorkspaces).mockImplementation(async (areaId) => ({
    items: areaId === healthy.id ? [{ id: 'tenant-a', name: 'Acme A.Ş.' }, { id: 'tenant-b', name: 'Beta Ltd.' }] : [],
  }))
})

describe('platform storage areas list', () => {
  it('shows capacity, availability, workspace count and shared volume state as text with no axe violations', async () => {
    const { container } = mount()
    const table = await screen.findByRole('table', { name: 'Depolama alanları' })
    expect(within(table).getAllByRole('row')).toHaveLength(4)
    expect(within(table).getByText('Erişilebilir')).toBeInTheDocument()
    expect(within(table).getByText('Doluluk uyarısı')).toBeInTheDocument()
    expect(within(table).getByText('Ulaşılamıyor')).toBeInTheDocument()
    expect(within(table).getAllByText('Ortak birim (2 alan)')).toHaveLength(2)
    expect(within(table).getByText('Ayrı birim')).toBeInTheDocument()
    expect(within(table).getByRole('progressbar', { name: 'Kaynak Alan doluluk oranı' })).toHaveAttribute('aria-valuetext', expect.stringContaining('100 B / 1 KB'))
    expect(within(table).getByText('Son kontrol: ' + formatDateTime(unreachable.lastCheckedAt))).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('shows no last check time and no serving warning for an area that never answered or has no workspaces', async () => {
    vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [area({ ...unreachable, lastCheckedAt: null, workspaceCount: 0 })] })
    const { container } = mount()
    const table = await screen.findByRole('table', { name: 'Depolama alanları' })
    expect(within(table).getByText('Henüz yanıt vermedi')).toBeInTheDocument()
    expect(within(table).queryByText('Hizmet vermiyor')).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('searches, filters, sorts and pages in the URL', async () => {
    const user = userEvent.setup()
    mount('/platform/storage/areas?search=Asili')
    await screen.findByText('Asılı Alan')
    expect(screen.queryByText('Kaynak Alan')).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(await screen.findByText('Kaynak Alan')).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Durum', expanded: false }))
    await user.click(await screen.findByRole('button', { name: /^Kullanılamıyor/ }))
    expect(screen.queryByText('Kaynak Alan')).not.toBeInTheDocument()
    expect(screen.getByText('Asılı Alan')).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('state=unreachable')

    await user.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    const table = screen.getByRole('table', { name: 'Depolama alanları' })
    await user.click(within(table).getByRole('button', { name: 'Ad' }))
    await user.click(within(table).getByRole('button', { name: 'Ad' }))
    expect(within(table).getAllByRole('row')[1]!.textContent).toContain('Asılı Alan')
    await user.click(screen.getByRole('button', { name: 'Birim', expanded: false }))
    await user.click(await screen.findByRole('button', { name: /^Ayrı birim/ }))
    expect(screen.queryByText('Ortak Alan')).not.toBeInTheDocument()
    expect(screen.getByRole('navigation', { name: 'Sayfalama' })).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Sayfa boyutu' })).toBeInTheDocument()
  })

  it('exposes reserved, root, mount check and reason in the column menu and details', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [
      area({ ...unreachable, mountCheckRequired: true, mountSource: '/dev/sdb1', reservedFreeBytes: 2_500_000_000, capacity: { ...unreachable.capacity, unavailableReason: 'not_mount' } }),
    ] })
    mount()
    await screen.findByText('Asılı Alan')
    expect(screen.queryByText('/mnt/asili')).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Sütunlar' }))
    await user.click(await screen.findByRole('checkbox', { name: 'Kök klasör' }))
    expect(screen.getByText('/mnt/asili')).toBeInTheDocument()
    await user.keyboard('{Escape}')

    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Asılı Alan') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const details = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText(formatGigabytes(2_500_000_000))).toBeInTheDocument()
    expect(details.getByText('/dev/sdb1')).toBeInTheDocument()
    expect(details.getByText('Klasör mount noktası değil.')).toBeInTheDocument()
  })

  it('shows "-" as the reason for an available area and "Bilinmiyor" only when unavailable without a known reason', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [
      healthy,
      area({ ...unreachable, capacity: { ...unreachable.capacity, unavailableReason: null } }),
    ] })
    mount()
    await screen.findByText('Kaynak Alan')
    const dialog = async (name: string) => {
      await user.click(screen.getByRole('button', { name: actionName('İşlemler', name) }))
      await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
      return within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    }
    expect((await dialog('Kaynak Alan')).getByText('-')).toBeInTheDocument()
    await user.keyboard('{Escape}')
    expect((await dialog('Asılı Alan')).getByText('Bilinmiyor')).toBeInTheDocument()
  })

  it('creates an area from the dialog and shows it in the list', async () => {
    const user = userEvent.setup()
    let current = [...areas]
    vi.mocked(storageApi.getStorageAreas).mockImplementation(async () => ({ items: current }))
    vi.mocked(storageApi.createStorageArea).mockImplementation(async (input) => {
      const created = area({ id: 'area-new', name: input.name ?? '', rootDirectory: input.rootDirectory ?? '', volumeIdentity: 'vol-new', workspaceCount: 0, serving: false })
      current = [...current, created]
      return created
    })
    mount()
    await screen.findByText('Kaynak Alan')
    await user.click(screen.getByRole('button', { name: 'Alan ekle' }))
    await user.type(await screen.findByRole('textbox', { name: /Alan adı/ }), 'Yeni Alan')
    await user.click(screen.getByRole('combobox', { name: 'Klasör' }))
    await user.click(await screen.findByRole('option', { name: /\/srv\/yeni/ }))
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(await screen.findByText('Yeni Alan')).toBeInTheDocument()
    expect(storageApi.createStorageArea).toHaveBeenCalledWith(expect.objectContaining({ name: 'Yeni Alan', rootDirectory: '/srv/yeni' }))
  })

  it('offers Alan ekle on an empty areas list and hides Clear filters when nothing is filtered', async () => {
    const user = userEvent.setup()
    let current: storageApi.StorageArea[] = []
    vi.mocked(storageApi.getStorageAreas).mockImplementation(async () => ({ items: current }))
    vi.mocked(storageApi.createStorageArea).mockImplementation(async (input) => {
      const created = area({ id: 'area-new', name: input.name ?? '', rootDirectory: input.rootDirectory ?? '', volumeIdentity: 'vol-new', workspaceCount: 0, serving: false })
      current = [...current, created]
      return created
    })
    const { container } = mount()
    expect(await screen.findByText('Henüz depolama alanı yok. İlk alanı ekleyin.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Filtreleri temizle' })).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Alan ekle' }))
    expect(await screen.findByRole('dialog', { name: 'Depolama alanı ekle' })).toBeInTheDocument()
    await user.type(await screen.findByRole('textbox', { name: /Alan adı/ }), 'Yeni Alan')
    await user.click(screen.getByRole('combobox', { name: 'Klasör' }))
    await user.click(await screen.findByRole('option', { name: /\/srv\/yeni/ }))
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(await screen.findByText('Yeni Alan')).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('shows Clear filters instead of Alan ekle when a search hides every area', async () => {
    vi.mocked(storageApi.getStorageAreas).mockResolvedValue({ items: [] })
    const { container } = mount('/platform/storage/areas?search=bulunmayan')
    expect(await screen.findByText('Aramaya uygun depolama alanı bulunamadı.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Alan ekle' })).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('opens a per-area workspace list with a real route back and a move action', async () => {
    const user = userEvent.setup()
    mount()
    const table = await screen.findByRole('table', { name: 'Depolama alanları' })
    await user.click(within(table).getByRole('link', { name: 'Kaynak Alan çalışma alanlarını aç' }))
    expect(await screen.findByText('Acme A.Ş.')).toBeInTheDocument()
    expect(screen.getByTestId('location')).toHaveTextContent('area=area-1')
    const back = screen.getByRole('link', { name: 'Alanlara dön' })
    expect(back).toHaveAttribute('href', '/platform/storage/areas')
    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Acme A.Ş.') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Taşı' }))
    expect(await screen.findByRole('heading', { name: 'Çalışma alanını taşı' })).toBeInTheDocument()
  })

  it('hides mutating controls on mobile while keeping read-only rows', async () => {
    setViewport(false)
    mount()
    expect(await screen.findByText('Kaynak Alan')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Alan ekle' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
  })

  it('edits name, reserve and root through PUT, refusing a populated area retarget with the API reason', async () => {
    const user = userEvent.setup()
    let current = [...areas]
    vi.mocked(storageApi.getStorageAreas).mockImplementation(async () => ({ items: current }))
    vi.mocked(storageApi.updateStorageArea).mockImplementation(async (areaId, input) => {
      const updated = current.find(item => item.id === areaId)!
      const next = { ...updated, name: input.name ?? updated.name, rootDirectory: input.rootDirectory ?? updated.rootDirectory }
      current = current.map(item => item.id === areaId ? next : item)
      return next
    })
    mount()
    await screen.findByText('Kaynak Alan')
    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Kaynak Alan') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    const dialog = await screen.findByRole('dialog', { name: 'Depolama alanını düzenle' })
    await user.clear(within(dialog).getByRole('textbox', { name: /Alan adı/ }))
    await user.type(within(dialog).getByRole('textbox', { name: /Alan adı/ }), 'Yeni Kaynak')
    await user.clear(within(dialog).getByRole('textbox', { name: /Ayrılan boş alan/ }))
    await user.type(within(dialog).getByRole('textbox', { name: /Ayrılan boş alan/ }), '2')
    await user.click(within(dialog).getByRole('button', { name: 'Değişiklikleri kaydet' }))
    expect(await screen.findByText('Yeni Kaynak')).toBeInTheDocument()
    expect(storageApi.updateStorageArea).toHaveBeenCalledWith('area-1', { name: 'Yeni Kaynak', reservedFreeBytes: 2_000_000_000 })

    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Yeni Kaynak') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Düzenle' }))
    const edit = await screen.findByRole('dialog', { name: 'Depolama alanını düzenle' })
    expect(within(edit).queryByRole('combobox', { name: 'Klasör' })).not.toBeInTheDocument()
    expect(within(edit).getByText(/kök klasör değiştirilemez/)).toBeInTheDocument()
    expect(storageApi.updateStorageArea).toHaveBeenCalledTimes(1)
  })

  it('disables, enables and deletes through their endpoints with honest consequence text', async () => {
    const user = userEvent.setup()
    const empty = area({ ...healthy, id: 'area-empty', name: 'Boş Alan', workspaceCount: 0 })
    let current = [empty, ...areas]
    vi.mocked(storageApi.getStorageAreas).mockImplementation(async () => ({ items: current }))
    vi.mocked(storageApi.updateStorageArea).mockImplementation(async (areaId, input) => {
      const next = { ...current.find(item => item.id === areaId)!, enabled: input.enabled ?? true }
      current = current.map(item => item.id === areaId ? next : item)
      return next
    })
    vi.mocked(storageApi.deleteStorageArea).mockImplementation(async (areaId) => {
      current = current.filter(item => item.id !== areaId)
    })
    mount()
    await screen.findByText('Boş Alan')

    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Boş Alan') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Devre dışı bırak' }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Bu alana yeni çalışma alanı yerleştirilmez ve taşınmaz. Buradaki çalışma alanlarının yedeklemesi ve geri yüklemesi sürer.')
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Devre dışı bırak' }))
    expect(storageApi.updateStorageArea).toHaveBeenCalledWith('area-empty', { enabled: false })
    expect(await within(screen.getByRole('table', { name: 'Depolama alanları' })).findByText('Devre dışı')).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Boş Alan') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    expect(screen.getByRole('dialog', { name: 'Teknik ayrıntılar' })).toHaveTextContent('Bu alana yeni çalışma alanı yerleştirilmez ve taşınmaz. Buradaki çalışma alanlarının yedeklemesi ve geri yüklemesi sürer.')
    await user.keyboard('{Escape}')

    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Boş Alan') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Etkinleştir' }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Bu alana yeni çalışma alanı yerleştirilebilir ve taşınabilir. Buradaki çalışma alanlarının yedeklemesi ve geri yüklemesi sürer.')
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Etkinleştir' }))
    expect(storageApi.updateStorageArea).toHaveBeenCalledWith('area-empty', { enabled: true })

    vi.mocked(storageApi.deleteStorageArea).mockRejectedValueOnce(new ApiError(409, { error: 'area_has_pending_move' }))
    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Boş Alan') }))
    await user.click(await screen.findByRole('menuitem', { name: 'Alanı sil' }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Hiçbir çalışma alanı etkilenmez. Klasördeki dosyalar silinmez.')
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Alanı sil' }))
    expect(screen.getAllByRole('alert').map(item => item.textContent).join(' ')).toContain('süren bir taşıma')

    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Alanı sil' }))
    expect(storageApi.deleteStorageArea).toHaveBeenCalledWith('area-empty')
    expect(screen.queryByText('Boş Alan')).not.toBeInTheDocument()
  })

  it('disables delete for an area with workspaces and shows the reason in the menu', async () => {
    const user = userEvent.setup()
    mount()
    await screen.findByText('Kaynak Alan')
    await user.click(screen.getByRole('button', { name: actionName('İşlemler', 'Kaynak Alan') }))
    const remove = await screen.findByRole('menuitem', { name: /Alanı sil/ })
    expect(remove).toHaveAttribute('aria-disabled', 'true')
    expect(remove).toHaveTextContent('çalışma alanı var')
    expect(storageApi.deleteStorageArea).not.toHaveBeenCalled()
  })

  it('shows English lifecycle copy and keeps all links on real routes with no axe violations', async () => {
    const { container } = mount()
    await screen.findByText('Kaynak Alan')
    expect(await axeViolations(container)).toEqual([])
    for (const link of screen.getAllByRole('link')) expect(link.getAttribute('href')).toMatch(/^\/platform\/storage\/areas/)
    container.remove()
    localStorage.setItem('bp_language', 'en')
    changeLanguage('en')
    try {
      const english = mount()
      await screen.findByRole('button', { name: actionName('Actions', 'Kaynak Alan') })
      await userEvent.click(screen.getByRole('button', { name: actionName('Actions', 'Kaynak Alan') }))
      expect(await screen.findByRole('menuitem', { name: 'Edit' })).toBeInTheDocument()
      expect(screen.getByRole('menuitem', { name: 'Disable' })).toBeInTheDocument()
      expect(screen.getByRole('menuitem', { name: /Delete area/ })).toBeInTheDocument()
      expect(await axeViolations(english.container)).toEqual([])
    } finally {
      localStorage.removeItem('bp_language')
      changeLanguage('tr')
    }
  })

  it('renders Turkish and English copy without raw codes', async () => {
    const view = mount()
    expect(await screen.findByText('Ulaşılamıyor')).toBeInTheDocument()
    expect(screen.queryByText(/probe_timeout/)).not.toBeInTheDocument()
    view.unmount()
    localStorage.setItem('bp_language', 'en')
    changeLanguage('en')
    try {
      mount()
      expect(await screen.findByText('Not reachable')).toBeInTheDocument()
      expect(screen.getByRole('button', { name: 'Add area' })).toBeInTheDocument()
    } finally {
      localStorage.removeItem('bp_language')
      changeLanguage('tr')
    }
  })
})
