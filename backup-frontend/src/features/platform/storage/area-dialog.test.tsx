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

const alerts = () => screen.getAllByRole('alert').map(item => item.textContent).join(' ')

function mount() {
  return renderPlatform(<StorageAreaDialog areas={[existing]} onClose={vi.fn()} />)
}

beforeEach(() => {
  setViewport(true)
  vi.resetAllMocks()
  changeLanguage('tr')
})

describe('storage area add dialog', () => {
  it('validates name, absolute root, reserve and mount source before calling the API', async () => {
    const user = userEvent.setup()
    const { container } = mount()

    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect((await screen.findAllByRole('alert')).map(item => item.textContent).join(' ')).toContain('Bir ad girin')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'İkinci Alan')
    await user.type(screen.getByRole('textbox', { name: /Kök klasör/ }), 'goreli/yol')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('mutlak')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.clear(screen.getByRole('textbox', { name: /Kök klasör/ }))
    await user.type(screen.getByRole('textbox', { name: /Kök klasör/ }), '/srv/ikinci')
    await user.type(screen.getByRole('textbox', { name: /Ayrılan boş alan/ }), '-5')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('geçersiz')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.clear(screen.getByRole('textbox', { name: /Ayrılan boş alan/ }))
    await user.click(screen.getByRole('checkbox', { name: /Bağlı disk kontrolü/ }))
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('kaynak gerekir')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()
    expect(await axeViolations(container)).toEqual([])
  })

  it('refuses duplicate name, same root and overlapping roots with the API rules', async () => {
    const user = userEvent.setup()
    mount()
    const name = screen.getByRole('textbox', { name: /Alan adı/ })
    const root = screen.getByRole('textbox', { name: /Kök klasör/ })

    await user.type(name, 'birinci alan')
    await user.type(root, '/srv/ikinci')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('Farklı bir ad girin')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.clear(name)
    await user.type(name, 'İkinci Alan')
    await user.clear(root)
    await user.type(root, '/srv/birinci/')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('Farklı bir klasör seçin')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()

    await user.clear(root)
    await user.type(root, '/srv/birinci/alt')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))
    expect(alerts()).toContain('Çakışmayan bir klasör seçin')
    expect(storageApi.createStorageArea).not.toHaveBeenCalled()
  })

  it('posts name, root, reserve and mount check and closes on success', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.createStorageArea).mockResolvedValue(existing)
    mount()

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'İkinci Alan')
    await user.type(screen.getByRole('textbox', { name: /Kök klasör/ }), '/srv/ikinci')
    await user.type(screen.getByRole('textbox', { name: /Ayrılan boş alan/ }), '2,5')
    expect(screen.getByText('Disk bağlı değilse boş klasöre yazmayı engeller.')).toBeInTheDocument()
    await user.click(screen.getByRole('checkbox', { name: /Bağlı disk kontrolü/ }))
    await user.type(screen.getByRole('textbox', { name: /Beklenen mount kaynağı/ }), '/dev/sdb1')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))

    expect(await vi.waitFor(() => expect(storageApi.createStorageArea).toHaveBeenCalledWith({
      name: 'İkinci Alan', rootDirectory: '/srv/ikinci', reservedFreeBytes: 2_500_000_000,
      mountCheck: { required: true, source: '/dev/sdb1' },
    }))).toBeDefined()
  })

  it('keeps the entered values and shows a plain refusal sentence with the next step', async () => {
    const user = userEvent.setup()
    vi.mocked(storageApi.createStorageArea).mockRejectedValue(new ApiError(400, { error: 'path_not_writable', field: 'rootDirectory' }))
    const view = mount()

    await user.type(screen.getByRole('textbox', { name: /Alan adı/ }), 'İkinci Alan')
    await user.type(screen.getByRole('textbox', { name: /Kök klasör/ }), '/srv/ikinci')
    await user.click(screen.getByRole('button', { name: 'Alanı ekle' }))

    expect(await screen.findByRole('alert')).toHaveTextContent('Kök klasör yazılabilir değil')
    expect(alerts()).not.toContain('path_not_writable')
    expect(screen.getByRole('textbox', { name: /Kök klasör/ })).toHaveValue('/srv/ikinci')
    expect(await axeViolations(view.container)).toEqual([])

    view.unmount()
    localStorage.setItem('bp_language', 'en')
    changeLanguage('en')
    try {
      mount()
      await userEvent.click(await screen.findByRole('button', { name: 'Add area' }))
      await userEvent.type(screen.getByRole('textbox', { name: /Area name/ }), 'Second Area')
      await userEvent.type(screen.getByRole('textbox', { name: /Root folder/ }), '/srv/second')
      await userEvent.click(screen.getByRole('button', { name: 'Add area' }))
      expect(await screen.findByRole('alert')).toHaveTextContent('Root folder is not writable')
    } finally {
      localStorage.removeItem('bp_language')
      changeLanguage('tr')
    }
  })

  it('refuses retargeting a populated area with the API reason and allows a clean retarget', async () => {
    const user = userEvent.setup()
    const populated: storageApi.StorageArea = { ...existing, id: 'area-2', name: 'Dolu Alan', rootDirectory: '/srv/dolu', workspaceCount: 2 }
    const onClose = vi.fn()
    const view = renderPlatform(<StorageAreaDialog areas={[existing, populated]} area={populated} onClose={onClose} />)

    const root = screen.getByRole('textbox', { name: /Kök klasör/ })
    expect(root).toHaveValue('/srv/dolu')
    expect(screen.getByRole('textbox', { name: /Alan adı/ })).toHaveValue('Dolu Alan')
    fireEvent.change(root, { target: { value: '/srv/yeni' } })
    await user.click(screen.getByRole('button', { name: 'Değişiklikleri kaydet' }))
    expect((await screen.findAllByRole('alert')).map(item => item.textContent).join(' ')).toContain('çalışma alanı var')
    expect(storageApi.updateStorageArea).not.toHaveBeenCalled()
    expect(await axeViolations(view.container)).toEqual([])

    fireEvent.change(root, { target: { value: '/srv/dolu' } })
    await user.click(screen.getByRole('button', { name: 'Değişiklikleri kaydet' }))
    expect(await vi.waitFor(() => expect(storageApi.updateStorageArea).toHaveBeenCalledWith('area-2', {}))).toBeDefined()
    expect(onClose).toHaveBeenCalled()
  })

  it('sends only changed fields, keeps the reserve on rename, and clears it to automatic when emptied', async () => {
    const user = userEvent.setup()
    const current: storageApi.StorageArea = { ...existing, id: 'area-3', name: 'Eski Ad', rootDirectory: '/srv/eski', reservedFreeBytes: 1_234_567_890,
      capacity: { ...existing.capacity, available: false, status: 'CapacityUnavailable', unavailableReason: 'unreadable' } }
    renderPlatform(<StorageAreaDialog areas={[current]} area={current} onClose={vi.fn()} />)

    const name = screen.getByRole('textbox', { name: /Alan adı/ })
    expect(screen.getByRole('textbox', { name: /Ayrılan boş alan/ })).toHaveValue('1.23')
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
