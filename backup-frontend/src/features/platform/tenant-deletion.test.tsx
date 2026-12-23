import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router-dom'
import { ApiError } from '@/lib/api/client'
import * as api from './api'
import { renderPlatform } from './test-utils'
import { axeViolations } from '@/test/axe'
import { TenantDeletionSection } from './tenant-deletion'

vi.mock('./api')

const replica = { replicaId: 'r1', artifactId: 'a1', provider: 'sftp', target: 'nas', key: 'job/a1.bak', status: 'Deleting', agentId: null, deleteAfter: '2026-12-01T10:00:00Z', abandonedAt: null, stopped: false, canRetry: false, failureCode: null }
const mount = () => renderPlatform(<TenantDeletionSection tenantId="tenant-a" tenantName="Acme A.Ş." />, {
  path: '/platform/tenants/tenant-a',
  routes: <><Route path="/platform/tenants/tenant-a" element={<TenantDeletionSection tenantId="tenant-a" tenantName="Acme A.Ş." />} /><Route path="/platform/tenants" element={<p>Tenant listesi</p>} /></>,
})

beforeEach(() => vi.resetAllMocks())

describe('tenant deletion', () => {
  it('requires typing the tenant name before the deletion request is sent', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue(null)
    vi.mocked(api.requestTenantDeletion).mockResolvedValue(undefined)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Çalışma alanını sil' }))
    const dialog = await screen.findByRole('alertdialog')
    const confirm = within(dialog).getByRole('button', { name: 'Silmeyi başlat' })
    expect(confirm).toBeDisabled()
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(confirm)
    await waitFor(() => expect(api.requestTenantDeletion).toHaveBeenCalledWith('tenant-a', 'Acme A.Ş.'))
  })

  it('shows the replicas still waiting for deletion and force-finishes only after the name is typed', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', pendingReplicas: [replica] })
    vi.mocked(api.forceFinishTenantDeletion).mockResolvedValue(undefined)
    mount()
    expect(await screen.findByText('job/a1.bak')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Zorla bitir' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(within(dialog).getByRole('button', { name: 'Zorla bitir' })).toBeDisabled()
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Zorla bitir' }))
    await waitFor(() => expect(api.forceFinishTenantDeletion).toHaveBeenCalledWith('tenant-a', 'Acme A.Ş.'))
    expect(await screen.findByText('Tenant listesi')).toBeInTheDocument()
  })

  it('explains why a normal completion was refused', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', pendingReplicas: [] })
    vi.mocked(api.completeTenantDeletion).mockRejectedValue(new ApiError(409, { code: 'secrets_unverifiable' }))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Silmeyi tamamla' }))
    const dialog = await screen.findByRole('alertdialog')
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Silmeyi tamamla' }))
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument()
    expect(screen.queryByText('Tenant listesi')).not.toBeInTheDocument()
  })

  it('names why a deletion stopped and lets the administrator start it again', async () => {
    const stopped = { ...replica, status: 'DeleteFailed', stopped: true, canRetry: true, failureCode: 'access_denied' }
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', pendingReplicas: [stopped] })
    vi.mocked(api.retryTenantDeletionReplica).mockResolvedValue(undefined)
    const { container } = mount()
    expect(await screen.findByText('Silme durduruldu')).toBeInTheDocument()
    expect(screen.getByText('Depolama erişim izni reddedildi.')).toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
    await userEvent.click(screen.getByRole('button', { name: 'Silmeyi yeniden dene' }))
    await waitFor(() => expect(api.retryTenantDeletionReplica).toHaveBeenCalledWith('tenant-a', 'r1'))
  })

  it('says that only force finish is left for a stopped copy that cannot be retried', async () => {
    const stopped = { ...replica, status: 'DeleteFailed', stopped: true, canRetry: false, failureCode: 'agent_revoked' }
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', pendingReplicas: [stopped] })
    mount()
    expect(await screen.findByText('Bu kopya yeniden denenemez. Geriye yalnızca zorla bitirmek kalır.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Silmeyi yeniden dene' })).not.toBeInTheDocument()
  })
})
