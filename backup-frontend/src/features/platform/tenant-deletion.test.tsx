import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router-dom'
import { ApiError } from '@/lib/api/client'
import * as api from './api'
import { paged, renderPlatform } from './test-utils'
import { axeViolations } from '@/test/axe'
import { TenantDeletionPanel, TenantDeletionRequest } from './tenant-deletion'
import type { TenantDeletionReplica, TenantDeletionStatus } from './types'

vi.mock('./api')

const stopped: TenantDeletionReplica = { replicaId: 'r1', fileName: 'a1.bak', provider: 'sftp', storageName: 'Ofis NAS', state: 'stopped', canRetry: true, failureCode: 'access_denied' }
const status: TenantDeletionStatus & { requestedAt: string } = { requestedAt: '2026-12-01T09:00:00Z', deleted: 4, waiting: 2, stopped: 1, retryable: 1, unverified: 0 }
const done: TenantDeletionStatus & { requestedAt: string } = { ...status, waiting: 0, stopped: 0, retryable: 0 }
const mount = (value: TenantDeletionStatus & { requestedAt: string } = status, editable = true) => {
  const ui = <TenantDeletionPanel tenantId="tenant-a" tenantName="Acme A.Ş." status={value} editable={editable} />
  return renderPlatform(ui, {
    path: '/platform/tenants/tenant-a',
    routes: <><Route path="/platform/tenants/tenant-a" element={ui} /><Route path="/platform/tenants" element={<p>Tenant listesi</p>} /></>,
  })
}

async function confirm(button: string) {
  await userEvent.click(await screen.findByRole('button', { name: button }))
  const dialog = await screen.findByRole('alertdialog')
  expect(within(dialog).getByRole('button', { name: button })).toBeDisabled()
  await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
  await userEvent.click(within(dialog).getByRole('button', { name: button }))
  return dialog
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getTenantDeletionReplicas).mockResolvedValue(paged([stopped]))
})

describe('tenant deletion', () => {
  it('requires typing the tenant name before the deletion request is sent', async () => {
    vi.mocked(api.requestTenantDeletion).mockResolvedValue(undefined)
    renderPlatform(<TenantDeletionRequest tenantId="tenant-a" tenantName="Acme A.Ş." />)
    await userEvent.click(screen.getByRole('button', { name: 'Çalışma alanını sil' }))
    const dialog = await screen.findByRole('alertdialog')
    const start = within(dialog).getByRole('button', { name: 'Silmeyi başlat' })
    expect(start).toBeDisabled()
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(start)
    await waitFor(() => expect(api.requestTenantDeletion).toHaveBeenCalledWith('tenant-a', 'Acme A.Ş.'))
  })

  it('counts the copies, holds completion back and names how many files force finish leaves behind', async () => {
    vi.mocked(api.forceFinishTenantDeletion).mockResolvedValue(undefined)
    mount()
    expect(await screen.findByText('4 silindi · 2 bekliyor · 1 durdu')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Silmeyi tamamla' })).toBeDisabled()
    expect(screen.getByText(/Kopya kaldığı için/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Zorla bitir' }))
    expect(within(await screen.findByRole('alertdialog')).getByText(/kalabilecek dosya sayısı: 3\./)).toBeInTheDocument()
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Vazgeç' }))
    await confirm('Zorla bitir')
    await waitFor(() => expect(api.forceFinishTenantDeletion).toHaveBeenCalledWith('tenant-a', 'Acme A.Ş.'))
    expect(await screen.findByText('Tenant listesi')).toBeInTheDocument()
  })

  it('shows the state without any action where nothing can be changed', async () => {
    mount(status, false)
    expect((await screen.findAllByText('a1.bak')).length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: /yeniden dene|Silmeyi tamamla|Zorla bitir/i })).not.toBeInTheDocument()
  })

  it('loads the list again after a refused retry and says why', async () => {
    vi.mocked(api.retryTenantDeletionReplica).mockRejectedValue(new ApiError(409, { code: 'not_retryable' }))
    mount()
    await userEvent.click((await screen.findAllByRole('button', { name: 'Yeniden dene: a1.bak' }))[0] as HTMLElement)
    expect(await screen.findByText(/silinmesi yeniden denenemez/)).toBeInTheDocument()
    await waitFor(() => expect(api.getTenantDeletionReplicas).toHaveBeenCalledTimes(2))
  })

  it('counts unverified copies apart from the waiting ones', async () => {
    mount({ ...status, unverified: 5 })
    expect(await screen.findByText('4 silindi · 2 bekliyor · 1 durdu · 5 doğrulanamadı')).toBeInTheDocument()
  })

  it('explains why a completion was refused once nothing is left', async () => {
    vi.mocked(api.completeTenantDeletion).mockRejectedValue(new ApiError(409, { code: 'secrets_unverifiable' }))
    mount(done)
    const dialog = await confirm('Silmeyi tamamla')
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument()
    expect(screen.queryByText('Tenant listesi')).not.toBeInTheDocument()
  })

  it('names why a copy stopped and retries it from its row or all at once', async () => {
    vi.mocked(api.retryTenantDeletionReplica).mockResolvedValue(undefined)
    vi.mocked(api.retryStoppedTenantDeletion).mockResolvedValue({ retried: 1 })
    const { container } = mount()
    expect((await screen.findAllByText('Depolama erişim izni reddedildi.')).length).toBeGreaterThan(0)
    expect(screen.getAllByText('Ofis NAS').length).toBeGreaterThan(0)
    expect(await axeViolations(container)).toEqual([])
    await userEvent.click(screen.getAllByRole('button', { name: 'Yeniden dene: a1.bak' })[0] as HTMLElement)
    await waitFor(() => expect(api.retryTenantDeletionReplica).toHaveBeenCalledWith('tenant-a', 'r1'))
    await userEvent.click(screen.getByRole('button', { name: 'Duranları yeniden dene (1)' }))
    await waitFor(() => expect(api.retryStoppedTenantDeletion).toHaveBeenCalledWith('tenant-a'))
  })

  it('offers no retry for a copy that cannot be retried and says why', async () => {
    vi.mocked(api.getTenantDeletionReplicas).mockResolvedValue(paged([{ ...stopped, canRetry: false }]))
    mount({ ...status, retryable: 0 })
    expect((await screen.findAllByText('Bu kopyayı yedekleme bilgisayarı siler; buradan yeniden denenemez.')).length).toBeGreaterThan(0)
    expect(screen.queryByRole('button', { name: /yeniden dene/i })).not.toBeInTheDocument()
  })
})
