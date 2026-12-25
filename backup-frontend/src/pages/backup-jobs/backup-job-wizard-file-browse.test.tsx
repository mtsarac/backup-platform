import { fireEvent, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, RouterProvider } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { changeLanguage } from '@/lib/i18n/runtime'
import { JobWizard } from '@/features/backup-jobs/job-wizard'
import { saveBackupJob } from '@/features/backup-jobs/api'
import { getAgents } from '@/features/agents/api'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { catalog, makeConnection, makeManaged } from '@/features/storage-connections/test-fixtures'
import { useFileBrowse } from '@/features/file-browsing/hooks'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('@/features/agents/api', () => ({ getAgents: vi.fn() }))
vi.mock('@/features/storage-connections/api', () => ({ getTenantConnections: vi.fn(), getTenantProviders: vi.fn() }))
vi.mock('@/features/storage/api', () => ({ getTenantStorageQuota: vi.fn() }))
vi.mock('@/features/backup-jobs/api', () => ({ saveBackupJob: vi.fn(), getBackupJobs: vi.fn(), startJobRun: vi.fn() }))
vi.mock('@/features/file-browsing/hooks', () => ({ useFileBrowse: vi.fn() }))

const browse = (data: unknown) => ({ isPending: false, error: null, refetch: vi.fn(), data }) as never

function mount() {
  const cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const router = createMemoryRouter([{ path: '/', element: <JobWizard onSaved={vi.fn()} /> }, { path: '/tenants/tenant-a/backup-jobs', element: <p>Job listesi</p> }], { initialEntries: ['/'] })
  return render(<QueryClientProvider client={cache}><RouterProvider router={router} /></QueryClientProvider>)
}

beforeEach(async () => {
  await changeLanguage('tr')
  vi.mocked(getAgents).mockResolvedValue([{ agentId: 'agent-a', hostName: 'Linux Agent', operationalStatus: 'Online', platform: 'Linux', capabilities: [{ identifier: 'file-system.browse', support: 'Supported' }] }] as never)
  vi.mocked(getTenantConnections).mockResolvedValue({ items: [makeConnection(), makeManaged()] } as never)
  vi.mocked(getTenantProviders).mockResolvedValue({ items: catalog } as never)
  vi.mocked(saveBackupJob).mockResolvedValue({ id: 'job-1', name: 'docs-job' } as never)
  vi.mocked(useFileBrowse).mockImplementation((_agentId, input) => {
    if (input.roots) return browse({ status: 'completed', entries: [{ name: 'files', relativePath: 'e2es3files', isDirectory: true }] })
    if (input.reference === 'e2es3files') return browse({ status: 'completed', entries: [{ name: 'docs', relativePath: 'docs', isDirectory: true }] })
    return browse({ status: 'completed', entries: [] })
  })
})

describe('job wizard with the real file tree picker', () => {
  it('keeps the chosen root, opens the tree, selects a folder and saves it', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('radio', { name: /Dosya ve klasörler/ }))
    await user.type(await screen.findByLabelText('İş adı'), 'docs-job')
    fireEvent.click(await screen.findByRole('combobox', { name: 'Yedekleme bilgisayarı' }))
    fireEvent.click(await screen.findByRole('option', { name: /Linux Agent/ }))

    const root = screen.getByRole('combobox', { name: 'Kaynak klasörü' })
    fireEvent.click(root)
    fireEvent.click(await screen.findByRole('option', { name: 'files' }))
    expect(root).toHaveValue('files')
    await user.click(await screen.findByRole('button', { name: 'Aç: files klasörü' }))
    await user.click(await screen.findByRole('checkbox', { name: 'docs' }))
    expect(screen.getByRole('checkbox', { name: 'docs' })).toBeChecked()

    for (let i = 0; i < 4 && !screen.queryByRole('button', { name: 'Kaydet' }); i++) fireEvent.click(screen.getByRole('button', { name: 'İleri' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Kaydet' })).toBeEnabled())
    await user.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(saveBackupJob).toHaveBeenCalledTimes(1))
    const saved = vi.mocked(saveBackupJob).mock.calls[0]![1] as { configuration: { database: string; files: { paths: string[] } } }
    expect(saved.configuration.database).toBe('e2es3files')
    expect(saved.configuration.files.paths).toEqual(['docs'])
  })
})
