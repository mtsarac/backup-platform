import { beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { Route } from 'react-router-dom'
import { ApiError } from '@/lib/api/client'
import * as api from './api'
import { renderPlatform } from './test-utils'
import { TenantDeletionSection } from './tenant-deletion'

vi.mock('./api')

const replica = { replicaId: 'r1', artifactId: 'a1', provider: 'sftp', target: 'nas', key: 'job/a1.bak', status: 'Deleting', agentId: null, deleteAfter: '2026-12-01T10:00:00Z', abandonedAt: null }
const mount = () => renderPlatform(<TenantDeletionSection tenantId="tenant-a" tenantName="Acme A.Ş." />, {
  path: '/platform/tenants/tenant-a',
  routes: <><Route path="/platform/tenants/tenant-a" element={<TenantDeletionSection tenantId="tenant-a" tenantName="Acme A.Ş." />} /><Route path="/platform/tenants" element={<p>Tenant listesi</p>} /></>,
})

beforeEach(() => vi.resetAllMocks())

describe('tenant deletion', () => {
  it('requires typing the tenant name before the deletion request is sent', async () => {
    vi.mocked(api.getTenantDeletion).mockRejectedValue(new ApiError(404))
    vi.mocked(api.requestTenantDeletion).mockResolvedValue(undefined)
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Çalışma alanını sil' }))
    const dialog = await screen.findByRole('dialog')
    const confirm = within(dialog).getByRole('button', { name: 'Silmeyi başlat' })
    expect(confirm).toBeDisabled()
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(confirm)
    await waitFor(() => expect(api.requestTenantDeletion).toHaveBeenCalledWith('tenant-a', 'Acme A.Ş.'))
  })

  it('shows the replicas still waiting for an agent and force-finishes only after the name is typed', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', pendingAgentReplicas: [replica] })
    vi.mocked(api.forceFinishTenantDeletion).mockResolvedValue(undefined)
    mount()
    expect(await screen.findByText('job/a1.bak')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Zorla bitir' }))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('button', { name: 'Zorla bitir' })).toBeDisabled()
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Zorla bitir' }))
    await waitFor(() => expect(api.forceFinishTenantDeletion).toHaveBeenCalledWith('tenant-a', 'Acme A.Ş.'))
    expect(await screen.findByText('Tenant listesi')).toBeInTheDocument()
  })

  it('explains why a normal completion was refused', async () => {
    vi.mocked(api.getTenantDeletion).mockResolvedValue({ requestedAt: '2026-12-01T09:00:00Z', pendingAgentReplicas: [] })
    vi.mocked(api.completeTenantDeletion).mockRejectedValue(new ApiError(409, { code: 'secrets_unverifiable' }))
    mount()
    await userEvent.click(await screen.findByRole('button', { name: 'Silmeyi tamamla' }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.type(within(dialog).getByRole('textbox'), 'Acme A.Ş.')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Silmeyi tamamla' }))
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument()
    expect(screen.queryByText('Tenant listesi')).not.toBeInTheDocument()
  })
})
