import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createMemoryRouter, createRoutesFromElements, Route, RouterProvider, useNavigate } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { AuthContext } from '@/features/auth/auth-context'
import { TenantProvider } from '@/features/tenancy/tenant-provider'
import { useTenant } from '@/features/tenancy/use-tenant'
import { getTenantConnections, getTenantProviders } from '@/features/storage-connections/api'
import { storageConnectionKeys } from '@/features/storage-connections/hooks'
import { catalog, makeConnection, makeManaged } from '@/features/storage-connections/test-fixtures'
import type { ConnectionView } from '@/features/storage-connections/types'
import { getTenantStorageQuota } from '@/features/storage/api'
import { makeTenantQuota } from '@/features/storage/test-data'
import { BackupJobWizardPage } from './backup-job-wizard-page'

vi.mock('@/features/agents/api', () => ({ getAgents: vi.fn().mockResolvedValue([{ agentId: 'agent-a', hostName: 'SQL Agent', operationalStatus: 'Online' }]) }))
vi.mock('@/features/storage-connections/api')
vi.mock('@/features/storage/api')
vi.mock('@/features/backup-jobs/api', () => ({ getBackupJob: vi.fn(), getBackupJobHealth: vi.fn(), getOccurrences: vi.fn(), saveBackupJob: vi.fn() }))

async function reachStorage(name: string) {
  fireEvent.click(await screen.findByRole('radio', { name: /^Veritabanı/ }))
  fireEvent.click(await screen.findByRole('button', { name: 'Elle yapılandır' }))
  fireEvent.change(screen.getByLabelText('İş adı'), { target: { value: name } })
  await waitFor(() => expect(screen.getByRole('combobox', { name: 'Yedekleme bilgisayarı' })).toHaveValue('SQL Agent'))
  fireEvent.change(screen.getByLabelText("SQL Server ana bilgisayarı / veritabanı sunucusu"), { target: { value: 'sql' } })
  fireEvent.change(screen.getByLabelText("Veritabanı"), { target: { value: 'ERP' } })
  fireEvent.click(screen.getByRole('button', { name: 'İleri' }))
}

function PickerShell() {
  const { switchTenant } = useTenant()
  const navigate = useNavigate()
  return <><button onClick={async () => { await switchTenant('tenant-b') }}>Switch tenant</button><button onClick={() => navigate('/tenants/tenant-b')}>Direct navigation</button><BackupJobWizardPage /></>
}

function mount(cache: QueryClient) {
  const tenants = [
    { tenantId: 'tenant-a', name: 'Tenant A' },
    { tenantId: 'tenant-b', name: 'Tenant B' },
  ]
  const router = createMemoryRouter(createRoutesFromElements(<><Route path="/tenants/:tenantId/*" element={<TenantProvider><PickerShell /></TenantProvider>} /><Route path="/tenants/:tenantId" element={<TenantProvider><PickerShell /></TenantProvider>} /><Route path="/" element={<p>Root</p>} /></>), { initialEntries: ['/tenants/tenant-a'] })
  return render(<QueryClientProvider client={cache}><AuthContext.Provider value={{ user: { userId: 'user', displayName: 'User', role: 'UserAdmin', isPlatformAdmin: false }, tenants, isAuthenticated: true, isLoading: false, error: null, sessionExpired: false, login: vi.fn(), completeSecondFactor: vi.fn(), logout: vi.fn(), clearAuth: vi.fn(), refresh: vi.fn() }}><RouterProvider router={router} /></AuthContext.Provider></QueryClientProvider>)
}

beforeEach(() => { vi.clearAllMocks(); vi.mocked(getTenantStorageQuota).mockResolvedValue(makeTenantQuota()) })
describe('job connection picker tenant lifecycle', () => {
  it.each(['Switch tenant', 'Direct navigation'])('with %s cancels old requests, removes connection/provider/job caches and remounts the form', async action => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
    const aConnections = [makeConnection(), makeManaged()]
    const lateRequest: { signal?: AbortSignal } = {}
    let resolveLate!: (value: { items: ConnectionView[] }) => void
    const lateResult = new Promise<{ items: ConnectionView[] }>(resolve => { resolveLate = resolve })
    let aCalls = 0
    vi.mocked(getTenantConnections).mockImplementation((tenantId, signal) => {
      if (tenantId === 'tenant-a') {
        if (++aCalls === 1) return Promise.resolve({ items: aConnections })
        lateRequest.signal = signal
        return lateResult
      }
      return Promise.resolve({ items: [makeConnection({ id: 'b-local', tenantId: 'tenant-b', name: 'B private Local' })] })
    })
    vi.mocked(getTenantProviders).mockImplementation(tenantId => Promise.resolve({ items: tenantId === 'tenant-a' ? catalog : [catalog[0]!] }))
    cache.setQueryData(['tenant', 'tenant-a', 'backup-jobs', 'job-a'], { name: 'A private job' })
    mount(cache)
    await reachStorage('A private form')
    await waitFor(() => expect(screen.getByLabelText('Depolama bağlantısı')).toBeEnabled())
    const choose = async (label: string, option: RegExp) => {
      const picker = screen.getByLabelText(label)
      fireEvent.change(picker, { target: { value: '' } })
      fireEvent.click(await within(document.getElementById(`${picker.id}-list`)!).findByRole('option', { name: option }))
    }
    await choose('Depolama sağlayıcısı', /Merkezi yönetilen depolama|Managed Storage/)
    await choose('Depolama bağlantısı', /Merkezi depolama|Managed/)
    void cache.refetchQueries({ queryKey: storageConnectionKeys.tenantList('tenant-a') })
    await waitFor(() => expect(lateRequest.signal).toBeDefined())
    await userEvent.click(screen.getByRole('button', { name: action }))
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('Kaydedilmemiş değişiklikler')
    expect(cache.getQueryData(['tenant', 'tenant-a', 'backup-jobs', 'job-a'])).toBeDefined()
    await userEvent.click(screen.getByRole('button', { name: 'Değişiklikleri at' }))
    await waitFor(() => expect(screen.queryByLabelText('İş adı')).not.toBeInTheDocument())
    await reachStorage('B form')
    const connection = screen.getByLabelText('Depolama bağlantısı')
    expect((connection as HTMLInputElement).value).toContain('B private Local')
    expect((screen.getByLabelText('Depolama sağlayıcısı') as HTMLInputElement).value).toMatch(/Local|Yerel/)
    fireEvent.change(connection, { target: { value: '' } })
    expect(screen.getByRole('option', { name: /B private Local.*Kullanılabilir/ })).toBeInTheDocument()
    expect(screen.queryByRole('option', { name: /Yönetilen Depolama|Merkezi depolama/ })).not.toBeInTheDocument()
    expect(lateRequest.signal?.aborted).toBe(true)
    await waitFor(() => expect(cache.getQueryCache().findAll({ queryKey: ['tenant', 'tenant-a'] })).toHaveLength(0))
    expect(cache.getQueryData(storageConnectionKeys.tenantProviders('tenant-a'))).toBeUndefined()
    expect(cache.getQueryData(['tenant', 'tenant-a', 'backup-jobs', 'job-a'])).toBeUndefined()
    await act(async () => { resolveLate({ items: aConnections }); await lateResult })
    expect(cache.getQueryData(storageConnectionKeys.tenantList('tenant-a'))).toBeUndefined()
    expect(screen.queryByRole('option', { name: /Yönetilen Depolama|Merkezi depolama/ })).not.toBeInTheDocument()
    expect(getTenantConnections).toHaveBeenLastCalledWith('tenant-b', expect.any(AbortSignal))
    cache.clear()
  })
})
