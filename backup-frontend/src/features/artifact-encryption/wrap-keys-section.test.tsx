import userEvent from '@testing-library/user-event'
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { renderPlatform } from '@/features/platform/test-utils'
import { actionName } from '@/lib/accessible-name'
import { ApiError } from '@/lib/api/client'
import * as api from './api'
import { makeWrapKey } from './test-fixtures'
import { WrapKeysSection } from './wrap-keys-section'

vi.mock('./api')
const keys = [makeWrapKey({ version: 2, state: 'Active', artifactCount: 1 }), makeWrapKey({ version: 1, keyId: 'c'.repeat(32), state: 'DecryptOnly', artifactCount: 7 }), makeWrapKey({ version: 0, keyId: 'd'.repeat(32), state: 'Retired', artifactCount: 0 })]
beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getWrapKeys).mockResolvedValue({ items: keys })
})
const mount = (editable = true) => renderPlatform(<WrapKeysSection tenantId="tenant-a" tenantName="Acme" editable={editable} />)

describe('tenant wrap key lifecycle', () => {
  it('sorts newest keys first and reverses the order from the creation header', async () => {
    vi.mocked(api.getWrapKeys).mockResolvedValue({ items: [
      makeWrapKey({ version: 1, state: 'DecryptOnly', artifactCount: 1, createdAt: '2026-01-01T00:00:00Z' }),
      makeWrapKey({ version: 2, state: 'Active', artifactCount: 2, createdAt: '2026-02-01T00:00:00Z' }),
    ] })
    mount()
    const rows = await screen.findAllByRole('row')
    expect(within(rows[1]!).getByText('2')).toBeInTheDocument()
    const header = screen.getByRole('columnheader', { name: 'Oluşturulma' })
    expect(header).toHaveAttribute('aria-sort', 'descending')
    fireEvent.click(within(header).getByRole('button'))
    expect(within(screen.getAllByRole('row')[1]!).getByText('1')).toBeInTheDocument()
    expect(header).toHaveAttribute('aria-sort', 'ascending')
  })

  it('lists versions with StatusBadge state, artifact impact and no key material', async () => {
    mount()
    const rows = await screen.findAllByRole('row')
    expect(rows).toHaveLength(4)
    expect(within(rows[1]!).getByText('Etkin').closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(within(rows[2]!).getByText('Yalnızca çözme').closest('[data-variant]')).toHaveAttribute('data-variant', 'neutral')
    expect(within(rows[2]!).getByText('7')).toBeInTheDocument()
    expect(within(rows[2]!).queryByText('c'.repeat(32))).toBeNull()
    await userEvent.click(within(rows[2]!).getByRole('button', { name: actionName('İşlemler', 'Satır işlemleri') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(dialog.getByText('c'.repeat(32))).toBeVisible()
    expect(dialog.getAllByRole('button', { name: /kopyala/i })[0]).toBeInTheDocument()
  })

  it('explains why the active key cannot be retired, offers retire only for decrypt-only keys, and shows details for every row', async () => {
    mount()
    const rows = await screen.findAllByRole('row')
    const menu = (row: HTMLElement) => within(row).getByRole('button', { name: actionName('İşlemler', 'Satır işlemleri') })
    expect(within(rows[1]!).getByText('Etkin anahtar önce döndürülmelidir.')).toBeInTheDocument()
    await userEvent.click(menu(rows[1]!))
    expect(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' })).toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Emekli et' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    expect(within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })).getByText(keys[0]!.keyId)).toBeVisible()
    await userEvent.click(screen.getAllByRole('button', { name: 'Kapat' })[0]!)
    await userEvent.click(menu(rows[2]!))
    expect(await screen.findByRole('menuitem', { name: 'Emekli et' })).toBeInTheDocument()
    await userEvent.click(menu(rows[3]!))
    expect(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' })).toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Emekli et' })).not.toBeInTheDocument()
  })

  it('rotates only after confirmation and refreshes the list', async () => {
    vi.mocked(api.rotateWrapKey).mockResolvedValue({ key: keys[0]!, previousKey: keys[1]! })
    mount()
    fireEvent.click(await screen.findByRole('button', { name: 'Anahtarı döndür' }))
    expect(api.rotateWrapKey).not.toHaveBeenCalled()
    expect(within(await screen.findByRole('alertdialog')).queryByRole('textbox')).not.toBeInTheDocument()
    fireEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Döndür' }))
    await waitFor(() => expect(api.rotateWrapKey).toHaveBeenCalledWith('tenant-a'))
    await waitFor(() => expect(api.getWrapKeys).toHaveBeenCalledTimes(2))
  })

  it('warns about the artifacts a retired key leaves unreadable online, then retires that version from the row menu', async () => {
    vi.mocked(api.retireWrapKey).mockResolvedValue({ key: { ...keys[1]!, state: 'Retired' } })
    mount()
    const rows = await screen.findAllByRole('row')
    await userEvent.click(within(rows[2]!).getByRole('button', { name: actionName('İşlemler', 'Satır işlemleri') }))
    const retireItem = await screen.findByRole('menuitem', { name: 'Emekli et' })
    expect(retireItem).toHaveClass('text-destructive')
    await userEvent.click(retireItem)
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveTextContent('7')
    expect(dialog).toHaveTextContent('çevrimdışı')
    const confirm = within(dialog).getByRole('button', { name: 'Emekli et' })
    expect(confirm).toBeDisabled()
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'acme' } })
    expect(confirm).toBeDisabled()
    expect(api.retireWrapKey).not.toHaveBeenCalled()
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: 'Acme' } })
    fireEvent.click(confirm)
    await waitFor(() => expect(api.retireWrapKey).toHaveBeenCalledWith('tenant-a', 1))
  })

  it('shows the server reason when retiring is refused', async () => {
    vi.mocked(api.retireWrapKey).mockRejectedValue(new ApiError(409, { error: 'cannot_retire_active_key' }))
    mount()
    const rows = await screen.findAllByRole('row')
    await userEvent.click(within(rows[2]!).getByRole('button', { name: actionName('İşlemler', 'Satır işlemleri') }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Emekli et' }))
    const dialog = within(await screen.findByRole('alertdialog'))
    fireEvent.change(dialog.getByRole('textbox'), { target: { value: 'Acme' } })
    fireEvent.click(dialog.getByRole('button', { name: 'Emekli et' }))
    expect(await screen.findByText('Etkin anahtar emekli edilemez. Önce anahtarı döndürün.')).toBeInTheDocument()
  })

  it('hides retire and rotation controls when not editable while keeping details', async () => {
    mount(false)
    expect(await screen.findByText('Etkin anahtar')).toBeInTheDocument()
    expect(screen.getByText('Önceki anahtar')).toBeInTheDocument()
    expect(screen.getByText('Kullanımdan kaldırılmış anahtar')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Anahtarı döndür' })).not.toBeInTheDocument()
    await userEvent.click(screen.getAllByRole('button', { name: actionName('İşlemler', 'Satır işlemleri') })[1]!)
    expect(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' })).toBeInTheDocument()
    expect(screen.queryByRole('menuitem', { name: 'Emekli et' })).not.toBeInTheDocument()
  })

  it('explains a tenant without encrypted backups yet', async () => {
    vi.mocked(api.getWrapKeys).mockResolvedValue({ items: [] })
    mount()
    expect(await screen.findByText(/henüz şifreli yedek almadı/)).toBeInTheDocument()
  })
})
