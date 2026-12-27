import { beforeEach, describe, expect, it, vi } from 'vitest'
import { fireEvent, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as storageApi from './api'
import { renderPlatform } from '@/features/platform/test-utils'
import { changeLanguage } from '@/lib/i18n/runtime'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import { ApiError } from '@/lib/api/client'
import { StorageAreaDialog } from './area-dialog'

vi.mock('./api')

const existing: storageApi.StorageArea = {
  id: 'area-1', name: 'Birinci Alan', rootDirectory: '/srv/birinci', volumeIdentity: 'vol-1', reservedFreeBytes: 0,
  enabled: true, mountCheckRequired: false, mountSource: null, createdAt: '2026-10-01T09:00:00Z', updatedAt: '2026-10-01T09:00:00Z',
  workspaceCount: 0, serving: false, lastCheckedAt: '2026-10-01T09:00:00Z',
  capacity: { totalBytes: 1000, usedBytes: 100, freeBytes: 900, allocatableBytes: 800, status: 'Available', available: true, unavailableReason: null, diagnostic: null },
}

const defaultMountedFolders: storageApi.MountedStorageFolder[] = [
  { path: '/srv/ikinci', mountSource: '/dev/sdb1', totalBytes: 2_000_000_000, freeBytes: 1_500_000_000, usable: true, unusableReason: null, usedByAreaId: null },
  { path: '/srv/birinci', mountSource: '/dev/sda2', totalBytes: 1_000_000_000, freeBytes: 900_000_000, usable: false, unusableReason: 'already_used', usedByAreaId: 'area-1' },
  { path: '/mnt/readonly', mountSource: '/dev/sdc1', totalBytes: 500_000_000, freeBytes: 200_000_000, usable: false, unusableReason: 'read_only_mount', usedByAreaId: null },
]

const alerts = () => screen.getAllByRole('alert').map(item => item.textContent).join(' ')

function mount() {
  return renderPlatform(<StorageAreaDialog areas={[existing]} onClose={vi.fn()} />)
}

beforeEach(() => {
  setViewport(true)
  vi.resetAllMocks()
  changeLanguage('tr')
  vi.mocked(storageApi.getMountedStorageFolders).mockResolvedValue({ items: defaultMountedFolders })
})

describe('storage area add dialog', () => {
  it('lists usable mounted folders and keeps unusable folders closed under one line', async () => {
    const user = userEvent.setup()
    const { container } = mount()

    const summary = await screen.findByText('Kullanılamayan 2 klasör')
    expect(summary.closest('details')).not.toHaveAttribute('open')
    await user.click(summary)
    expect(summary.closest('details')).toHaveAttribute('open')
    expect(screen.getByText('/mnt/readonly')).toBeInTheDocument()
    expect(screen.getByText('Salt okunur olarak bağlı.')).toBeInTheDocument()
    expect(screen.getByText('Başka bir depolama alanı tarafından kullanılıyor.')).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect((await screen.findAllByRole('alert')).map(item => item.textContent).join(' ')).toContain('Bir ad girin')
    expect(alerts()).toContain('Bağlı bir klasör seçin')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'İkinci Alan')
    const folder = screen.getByRole('combobox', { name: 'Klasör' })
    expect(folder.closest('div')?.parentElement?.querySelector('label')).toHaveClass('required-mark')
    await user.click(folder)
    const option = await screen.findByRole('option', { name: /\/srv\/ikinci/ })
    expect(option.textContent).toContain('boş')
    await user.click(option)

    await user.type(screen.getByRole('textbox', { name: /Ayrılan boş alan/ }), '-5')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('geçersiz')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.clear(screen.getByRole('textbox', { name: /Ayrılan boş alan/ }))
    expect(await axeViolations(container)).toEqual([])
  })

  it('refuses duplicate name before calling the API', async () => {
    const user = userEvent.setup()
    mount()
    await screen.findByText('Kullanılamayan 2 klasör')

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'birinci alan')
    await user.click(screen.getByRole('combobox', { name: 'Klasör' }))
    await user.click(await screen.findByRole('option', { name: /\/srv\/ikinci/ }))
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('Farklı bir ad girin')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()
  })

  it('posts picked mounted folder, shows its mount source read-only, and closes on success', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.createStorageArea).mockResolvedValue(existing)
    mount()
    await screen.findByText('Kullanılamayan 2 klasör')

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'İkinci Alan')
    await user.click(screen.getByRole('combobox', { name: 'Klasör' }))
    await user.click(await screen.findByRole('option', { name: /\/srv\/ikinci/ }))
    await user.type(screen.getByRole('textbox', { name: /Ayrılan boş alan/ }), '2,5')
    expect(screen.getByText('Disk bağlı değilse boş klasöre yazmayı engeller.')).toBeInTheDocument()
    await user.click(screen.getByRole('checkbox', { name: /Bağlı disk kontrolü/ }))
    expect(screen.queryByRole('textbox', { name: /Beklenen mount kaynağı/ })).not.toBeInTheDocument()
    expect(screen.getByText('/dev/sdb1')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))

    expect(await vi.waitFor(() => expect(storageApi.createStorageArea).toHaveBeenCalledWith({
      name: 'İkinci Alan', rootDirectory: '/srv/ikinci', reservedFreeBytes: 2_500_000_000,
      mountCheck: { required: true, source: '/dev/sdb1' },
    }))).toBeDefined()
  })

  it('shows a plain warning when no usable mounted folder exists', async () => {
    vi.mocked(storageApi.getMountedStorageFolders).mockResolvedValue({
      items: [{ path: '/mnt/readonly', mountSource: '/dev/sdc1', totalBytes: 500_000_000, freeBytes: 200_000_000, usable: false, unusableReason: 'read_only_mount', usedByAreaId: null }],
    })
    const { container } = mount()
    expect(await screen.findByText(/kullanılabilecek bağlı bir klasör bulunamadı/)).toBeInTheDocument()
    expect(screen.getByRole('combobox', { name: 'Klasör' })).toBeDisabled()
    expect(await axeViolations(container)).toEqual([])
  })

  it('shows a plain cause when mount info is unavailable', async () => {
    vi.mocked(storageApi.getMountedStorageFolders).mockRejectedValue(new ApiError(503, { error: 'mount_info_unavailable' }))
    const { container } = mount()
    expect(await screen.findByText('Bağlı klasörler okunamadı. API konteynerinin bağlı disk bilgisine erişilemiyor.')).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('shows Yanıt vermiyor for a mount that did not answer', async () => {
    vi.mocked(storageApi.getMountedStorageFolders).mockResolvedValue({
      items: [{ path: '/mnt/dead', mountSource: 'server:/export', totalBytes: null, freeBytes: null, usable: false, unusableReason: 'not_responding', usedByAreaId: null }],
    })
    mount()
    await userEvent.click(await screen.findByText('Kullanılamayan 1 klasör'))
    expect(screen.getByText('Yanıt vermiyor')).toBeInTheDocument()
    expect(screen.getByText('Boyut ölçülemedi')).toBeInTheDocument()
  })

  it('keeps the selected folder and shows a plain refusal sentence on API rejection', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.createStorageArea).mockRejectedValue(new ApiError(400, { error: 'path_not_writable', field: 'rootDirectory' }))
    const view = mount()
    await screen.findByText('Kullanılamayan 2 klasör')

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'İkinci Alan')
    await user.click(screen.getByRole('combobox', { name: 'Klasör' }))
    await user.click(await screen.findByRole('option', { name: /\/srv\/ikinci/ }))
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Kök klasör yazılabilir değil')
    expect(alerts()).not.toContain('path_not_writable')
    expect(screen.getByRole('combobox', { name: 'Klasör' })).toHaveValue('/srv/ikinci')
    expect(await axeViolations(view.container)).toEqual([])

    view.unmount()
    localStorage.setItem('bp_language', 'en')
    changeLanguage('en')
    try {
      mount()
      await screen.findByText('2 unusable folders')
      await userEvent.type(screen.getByRole('textbox', { name: /Area name/ }), 'Second Area')
      await userEvent.click(screen.getByRole('combobox', { name: 'Folder' }))
      await userEvent.click(await screen.findByRole('option', { name: /\/srv\/ikinci/ }))
      await userEvent.click(screen.getByRole('button', { name: 'Add area' }))
      expect(await screen.findByRole('alert')).toHaveTextContent('Root folder is not writable')
    } finally {
      localStorage.removeItem('bp_language')
      changeLanguage('tr')
    }
  })

  it('locks the root folder when editing an area that has workspaces', async () => {
    const user = userEvent.setup()
    const populated: storageApi.StorageArea = { ...existing, id: 'area-2', name: 'Dolu Alan', rootDirectory: '/srv/dolu', workspaceCount: 2 }
    const onClose = vi.fn()
    const view = renderPlatform(<StorageAreaDialog areas={[existing, populated]} area={populated} onClose={onClose} />)

    expect(screen.getByText('/srv/dolu')).toBeInTheDocument()
    expect(screen.getByText(/kök klasör değiştirilemez/)).toBeInTheDocument()
    expect(screen.queryByRole('combobox', { name: 'Klasör' })).not.toBeInTheDocument()
    expect(await axeViolations(view.container)).toEqual([])

    await user.click(screen.getByRole('button', { name: 'Değişiklikleri kaydet' }))
    expect(storageApi.updateStorageArea).not.toHaveBeenCalled()
    expect(onClose).toHaveBeenCalled()
  })

  it('sends only changed fields, keeps the reserve on rename, and clears it to automatic when emptied', async () => {
    const user = userEvent.setup()
    const current: storageApi.StorageArea = { ...existing, id: 'area-3', name: 'Eski Ad', rootDirectory: '/srv/eski', reservedFreeBytes: 1_234_567_890,
      capacity: { ...existing.capacity, available: false, status: 'CapacityUnavailable', unavailableReason: 'unreadable' } }
    renderPlatform(<StorageAreaDialog areas={[current]} area={current} onClose={vi.fn()} />)

    const name = screen.getByRole('textbox', { name: /Alan adı/ })
    expect(screen.getByRole('textbox', { name: /Ayrılan boş alan/ })).toHaveValue('1,23')
    fireEvent.change(name, { target: { value: 'Yeni Ad' } })
    await user.click(screen.getByRole('button', { name: 'Değişiklikleri kaydet' }))
    expect(await vi.waitFor(() => expect(storageApi.updateStorageArea).toHaveBeenCalledWith('area-3', { name: 'Yeni Ad' }))).toBeDefined()

    fireEvent.change(name, { target: { value: 'Eski Ad' } })
    vi.mocked(storageApi.updateStorageArea).mockClear()
    const reserve = screen.getByRole('textbox', { name: /Ayrılan boş alan/ })
    fireEvent.change(reserve, { target: { value: '' } })
    await user.click(screen.getByRole('button', { name: 'Değişiklikleri kaydet' }))
    expect(await vi.waitFor(() => expect(storageApi.updateStorageArea).toHaveBeenCalledWith('area-3', { clearReservedFreeBytes: true }))).toBeDefined()
  })
})
