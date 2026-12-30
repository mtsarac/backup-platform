import { actionName } from '@/lib/accessible-name'
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { chooseOption } from '@/test/select'
import axe from 'axe-core'
import userEvent from '@testing-library/user-event'
import { render } from '@/test/render'
import { setViewport, setViewportWidth } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import type { ReactNode } from 'react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ArtifactActions } from '@/features/artifacts/artifact-actions'
import { SharesPage } from '@/pages/shares/shares-page'
import { PlatformSharesPage } from '@/pages/platform/platform-shares-page'
import { ApiError, apiRequest } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import type * as ApiClient from '@/lib/api/client'
import type { BackupArtifact } from '@/features/artifacts/types'
import type { BackupShareView, DownloadAttemptView } from './types'
vi.mock('@/features/artifacts/artifact-run-link', () => ({ ArtifactRunLink: ({ children }: { children: ReactNode }) => <span>{children}</span> }))

vi.mock('@/lib/api/client', async (importOriginal) => {
  const actual = await importOriginal<typeof ApiClient>()
  return {
    ...actual,
    apiRequest: vi.fn(),
    API_BASE_URL: '/api',
    tenantPath: (tenantId: string, path: string) => `tenants/${tenantId}/${path}`,
  }
})

const permissions = vi.hoisted(() => ({ role: 'UserAdmin' }))
vi.mock('@/features/tenancy/use-tenant', () => ({
  useTenant: () => ({ tenantId: 'tenant-a' }),
}))
vi.mock('@/features/auth/use-auth', () => ({
  useAuth: () => ({ user: { role: permissions.role } }),
}))

const testArtifact: BackupArtifact = {
  id: 'artifact-1',
  sizeBytes: 1024,
  sourceChecksum: 'src123',
  artifactChecksum: 'art123',
  checksumAlgorithm: 'sha256',
  createdAt: '2026-11-11T10:00:00Z',
  state: 'Available',
  acceptedAt: null,
  retentionExpiresAt: null,
  retentionPinnedAt: null,
  deleteAfter: null,
  deleteReason: null,
  runId: 'run-1',
  jobId: 'job-1',
  attemptId: 'attempt-1',
  jobName: 'Daily Backup',
  databaseName: 'ProductionDb',
  backupType: 'Differential',
  cancelDeleteAllowed: true,
  replicas: [
    {
      id: 'replica-1',
      storageProvider: 'central',
      storageConnectionId: 'conn-1',
      storageTarget: 'default',
      key: 'test.bak',
      sizeBytes: 1024,
      checksum: 'art123',
      checksumAlgorithm: 'sha256',
      verificationState: 'Verified',
      verificationMethod: 'ReadBack',
      createdAt: '2026-11-11T10:00:00Z',
      verifiedAt: '2026-11-11T10:01:00Z',
      status: 'Available',
      usable: true,
      deleteRequestedAt: null,
      deleteAfter: null,
      deleteReason: null,
      deletedAt: null,
      deleteAttempts: 0,
      deleteFailureCode: null,
      deleteNextAttemptAt: null,
      deletionExecutor: 'Backend',
      waitingForAgent: false,
    },
  ],
}

const testShare: BackupShareView = {
  id: 'share-1',
  tenantId: 'tenant-a',
  artifactId: 'artifact-1',
  createdByUserId: 'user-admin-1',
  createdByRole: 'UserAdmin',
  reason: 'Audit inspection',
  createdAtUtc: '2026-11-11T12:00:00Z',
  expiresAtUtc: '2026-11-12T12:00:00Z',
  revokedAtUtc: null,
  revokedByUserId: null,
  status: 'Active',
  artifactName: 'ProductionDb',
  createdByDisplayName: 'Admin Alice',
}

const expiredShare: BackupShareView = {
  ...testShare,
  id: 'share-2',
  status: 'Expired',
  expiresAtUtc: '2026-11-10T12:00:00Z',
  reason: 'Past diagnostic',
}

const revokedShare: BackupShareView = {
  ...testShare,
  id: 'share-3',
  status: 'Revoked',
  revokedAtUtc: '2026-11-11T14:00:00Z',
  revokedByUserId: 'user-admin-1',
  reason: 'Cancelled early',
}

const platformShare: BackupShareView = {
  id: 'share-platform-1',
  tenantId: 'tenant-b',
  tenantName: 'Acme Corp',
  artifactId: 'artifact-2',
  createdByUserId: 'platform-user-1',
  createdByRole: 'PlatformAdmin',
  reason: 'Platform incident investigation',
  createdAtUtc: '2026-11-11T13:00:00Z',
  expiresAtUtc: '2026-11-12T13:00:00Z',
  revokedAtUtc: null,
  revokedByUserId: null,
  status: 'Active',
  artifactName: 'AnalyticsDb',
  createdByDisplayName: 'Super Admin',
}

const platformAdminShare: BackupShareView = {
  ...testShare,
  id: 'share-pa',
  createdByUserId: 'platform-admin-1',
  createdByRole: 'PlatformAdmin',
  createdByDisplayName: 'Platform Admin Peter',
}

const completedAttempt: DownloadAttemptView = {
  id: 'attempt-completed-1',
  shareId: 'share-1',
  tenantId: 'tenant-a',
  tenantName: 'Tenant A',
  artifactId: 'artifact-1',
  artifactName: 'ProductionDb',
  initiatingUserId: 'platform-user-1',
  initiatingUserDisplayName: 'Super Admin',
  startedAtUtc: '2026-11-11T14:00:00Z',
  endedAtUtc: '2026-11-11T14:01:00Z',
  result: 'Completed',
  bytesTransferred: 2048,
  failureReason: null,
  decrypted: true,
}

const refusedAttempt: DownloadAttemptView = {
  id: 'attempt-refused-1',
  shareId: 'share-3',
  tenantId: 'tenant-a',
  tenantName: 'Tenant A',
  artifactId: 'artifact-1',
  artifactName: 'ProductionDb',
  initiatingUserId: 'platform-user-1',
  initiatingUserDisplayName: 'Super Admin',
  startedAtUtc: '2026-11-11T15:00:00Z',
  endedAtUtc: '2026-11-11T15:00:00Z',
  result: 'Refused',
  bytesTransferred: 0,
  failureReason: 'share_revoked',
  decrypted: false,
}

const failedAttempt: DownloadAttemptView = {
  id: 'attempt-failed-1',
  shareId: 'share-platform-1',
  tenantId: 'tenant-b',
  tenantName: 'Acme Corp',
  artifactId: 'artifact-2',
  artifactName: 'AnalyticsDb',
  initiatingUserId: 'platform-user-1',
  initiatingUserDisplayName: 'Super Admin',
  startedAtUtc: '2026-11-11T16:00:00Z',
  endedAtUtc: '2026-11-11T16:00:30Z',
  result: 'Failed',
  bytesTransferred: 512,
  failureReason: 'integrity_mismatch',
  decrypted: false,
}
const request = vi.mocked(apiRequest)

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
})

beforeEach(() => {
  permissions.role = 'UserAdmin'
})

async function renderDetailPage() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={['/tenants/tenant-a/artifacts/artifact-1']}>
        <Routes>
          <Route path="/tenants/:tenantId/artifacts/:id" element={<ArtifactActions id="artifact-1" />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  fireEvent.click(await screen.findByRole('button', { name: 'Paylaş' }))
  return queryClient
}
function LocationSearch() {
  return <output data-testid="location-search">{useLocation().search}</output>
}


const attemptPage = (items: DownloadAttemptView[], totalCount = items.length) => ({ items, totalCount, page: 1, pageSize: 25 })
const attemptCalls = () => request.mock.calls.map(call => String(call[0]!)).filter(path => path.includes('download-attempts'))

function renderSharesPage(path = '/tenants/tenant-a/backup-shares') {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <LocationSearch />
        <Routes>
          <Route path="/tenants/:tenantId/backup-shares" element={<SharesPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  return queryClient
}

function renderPlatformSharesPage(path = '/platform/shares') {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  render(
    <QueryClientProvider client={queryClient}>
      <MemoryRouter initialEntries={[path]}>
        <LocationSearch />
        <Routes>
          <Route path="/platform/shares" element={<PlatformSharesPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  return queryClient
}

const openActions = async (name = /^İşlemler/, index = 0) => {
  await userEvent.click((await screen.findAllByRole('button', { name }))[index]!)
}

describe('BackupShare frontend', () => {
  it('renders artifact detail share section and existing shares', async () => {
    request.mockImplementation(async (path: string) => {
      if (path.includes('backup-shares') || path.includes('/shares')) return [testShare]
      if (path.includes('repairs')) return []
      if (path.endsWith('backup-artifacts/artifact-1')) return testArtifact
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    await renderDetailPage()

    await waitFor(() => {
      expect(screen.getByText('Paylaşımlar')).toBeInTheDocument()
      expect(screen.getByText('Audit inspection')).toBeInTheDocument()
      expect(screen.getByText('Admin Alice')).toBeInTheDocument()
      expect(screen.getByText('Kullanıcı')).toBeInTheDocument()
      expect(screen.getByText('Aktif')).toBeInTheDocument()
    })
  })

  it('lets a PlatformAdmin create and download an active share from the customer backup', async () => {
    permissions.role = 'PlatformAdmin'
    let created = false
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.endsWith('/shares')) { created = true; return platformAdminShare }
      if (path.includes('backup-shares') || path.includes('/shares')) return created ? [platformAdminShare] : []
      if (path.includes('repairs')) return []
      if (path.endsWith('backup-artifacts/artifact-1')) return testArtifact
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })
    await renderDetailPage()
    fireEvent.click(await screen.findByRole('button', { name: 'Paylaşım oluştur' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Paylaşım oluştur' }))
    await waitFor(() => expect(request).toHaveBeenCalledWith(
      'tenants/tenant-a/backup-artifacts/artifact-1/shares',
      expect.objectContaining({ method: 'POST', json: { durationHours: 24, reason: undefined } })
    ))
    expect(await screen.findByRole('button', { name: 'İndir' })).toBeVisible()
  })

  it('creates a share from artifact detail with default duration', async () => {
    request.mockImplementation(async (path: string, options?: { method?: string; json?: unknown }) => {
      if (options?.method === 'POST') {
        return { ...testShare, reason: 'Custom check' }
      }
      if (path.includes('backup-shares') || path.includes('/shares')) return []
      if (path.includes('repairs')) return []
      if (path.endsWith('backup-artifacts/artifact-1')) return testArtifact
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    await renderDetailPage()

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Paylaşım oluştur' })).toBeInTheDocument()
    })

    fireEvent.click(screen.getByRole('button', { name: 'Paylaşım oluştur' }))

    await waitFor(() => {
      expect(screen.getByText('Yeni paylaşım oluştur')).toBeInTheDocument()
    })

    const reasonInput = screen.getByPlaceholderText('Paylaşım gerekçesini yazın')
    fireEvent.change(reasonInput, { target: { value: 'Custom check' } })

    const submitButtons = screen.getAllByRole('button', { name: 'Paylaşım oluştur' })
    fireEvent.click(submitButtons[submitButtons.length - 1]!)

    await waitFor(() => {
      expect(request).toHaveBeenCalledWith(
        'tenants/tenant-a/backup-artifacts/artifact-1/shares',
        expect.objectContaining({
          method: 'POST',
          json: { durationHours: 24, reason: 'Custom check' },
        })
      )
    })
  })

  it('offers only 1 saat / 24 saat / 3 gün when creating, with no free number field', async () => {
    request.mockImplementation(async (path: string) => {
      if (path.includes('backup-shares') || path.includes('/shares')) return []
      if (path.includes('repairs')) return []
      if (path.endsWith('backup-artifacts/artifact-1')) return testArtifact
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    await renderDetailPage()
    fireEvent.click(await screen.findByRole('button', { name: 'Paylaşım oluştur' }))

    const select = await screen.findByRole('combobox', { name: 'Süre' })
    expect(within(select).getAllByRole('option').map((option) => option.textContent)).toEqual(['1 saat', '24 saat', '3 gün'])
    expect(screen.queryByRole('spinbutton')).not.toBeInTheDocument()
    fireEvent.change(select, { target: { value: '72' } })
    const submitButtons = screen.getAllByRole('button', { name: 'Paylaşım oluştur' })
    fireEvent.click(submitButtons[submitButtons.length - 1]!)
    await waitFor(() => expect(request).toHaveBeenCalledWith('tenants/tenant-a/backup-artifacts/artifact-1/shares', expect.objectContaining({ method: 'POST', json: { durationHours: 72, reason: undefined } })))
  })

  it('disables share creation when artifact has no verified available replica', async () => {
    const unverifiedArtifact = {
      ...testArtifact,
      replicas: [{ ...testArtifact.replicas[0]!, status: 'Deleted' }],
    }

    request.mockImplementation(async (path: string) => {
      if (path.includes('backup-shares') || path.includes('/shares')) return []
      if (path.includes('repairs')) return []
      if (path.endsWith('backup-artifacts/artifact-1')) return unverifiedArtifact
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    await renderDetailPage()

    await waitFor(() => {
      const button = screen.getByRole('button', { name: 'Paylaşım oluştur' })
      expect(button).toBeDisabled()
      expect(
        screen.getByText('İndirilebilir doğrulanmış bir kopya bulunmadığından paylaşım oluşturulamaz.')
      ).toBeInTheDocument()
    })
  })

  it('renders Paylaşımlarım page with active, expired, and revoked shares', async () => {
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare, expiredShare, revokedShare]))

    renderSharesPage()

    await waitFor(() => {
      expect(screen.getByRole('table', { name: 'Paylaşımlarım' })).toBeInTheDocument()
      expect(screen.getAllByText('ProductionDb')).toHaveLength(3)
      expect(within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getByText('Aktif')).toBeInTheDocument()
      expect(within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getByText('Süresi doldu')).toBeInTheDocument()
      expect(within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getByText('İptal edildi')).toBeInTheDocument()
    })
  })

  it('renders empty state in Paylaşımlarım when no shares exist', async () => {
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []))

    renderSharesPage()

    await waitFor(() => {
      expect(screen.getByText("Henüz paylaşım yok. Bir yedeğin ayrıntısından Platform Yöneticisi'ne süreli indirme izni verebilirsiniz.")).toBeInTheDocument()
      expect(screen.getByRole('link', { name: 'Yedek dosyalarını aç' })).toHaveAttribute('href', '/tenants/tenant-a/backup-runs')
    })
  })

  it('shows PlatformAdmin-created shares in Paylaşımlarım as read-only with PlatformAdmin role', async () => {
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [platformShare]))

    renderSharesPage()

    await waitFor(() => {
      expect(screen.getByText('AnalyticsDb')).toBeInTheDocument()
      expect(screen.getByText('Platform incident investigation')).toBeInTheDocument()
      expect(screen.getByText('Super Admin')).toBeInTheDocument()
      expect(screen.getByText('Platform yöneticisi')).toBeInTheDocument()
      expect(within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getByText('Aktif')).toBeInTheDocument()
      expect(screen.queryByRole('button', { name: /uzat|iptal|İşlemler/i })).not.toBeInTheDocument()
    })
  })

  it('renders Paylaşılan yedekler page with cross-tenant shares, the workspace under each file, and status filter', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/backup-shares')) return [platformShare, testShare]
      if (path.includes('platform/tenants')) {
        return {
          items: [
            { tenantId: 'tenant-a', name: 'Tenant A' },
            { tenantId: 'tenant-b', name: 'Acme Corp' },
          ],
          totalCount: 2,
          pageSize: 100,
          page: 1,
        }
      }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    renderPlatformSharesPage()

    await waitFor(() => {
      expect(screen.getByRole('heading', { name: 'Paylaşılan yedekler' })).toBeInTheDocument()
      expect(screen.getByText('Acme Corp')).toBeInTheDocument()
      expect(screen.getByText('Platform incident investigation')).toBeInTheDocument()
      expect(screen.getByText('Super Admin')).toBeInTheDocument()
      expect(screen.getByText('Platform yöneticisi')).toBeInTheDocument()
      expect(screen.getByRole('searchbox', { name: 'Paylaşım ara' })).toBeInTheDocument()
      expect(screen.getAllByRole('button', { name: /^Durum/ })[0]).toBeInTheDocument()
      expect(screen.getByRole('button', { name: 'Paylaşım oluştur' })).toBeInTheDocument()
    })
  })

  it('restores and updates client search, status and sorting on the shares page', async () => {
    request.mockImplementation(async (path: string) => path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare, { ...expiredShare, artifactName: 'ArchiveDb', createdAtUtc: '2026-11-13T12:00:00Z' }])
    renderSharesPage('/tenants/tenant-a/backup-shares?status=Expired&search=archive')
    const table = await screen.findByRole('table', { name: 'Paylaşımlarım' })
    expect(within(table).getByText('ArchiveDb')).toBeInTheDocument()
    expect(within(table).queryByText('ProductionDb')).not.toBeInTheDocument()
    fireEvent.change(screen.getByRole('searchbox', { name: 'Paylaşım ara' }), { target: { value: 'missing' } })
    fireEvent.blur(screen.getByRole('searchbox', { name: 'Paylaşım ara' }))
    expect(screen.getByText('Seçilen filtrelere uygun paylaşım bulunamadı.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(screen.getByTestId('location-search')).toHaveTextContent('')
    const rows = within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getAllByRole('row')
    expect(rows[1]!).toHaveTextContent('ArchiveDb')
    fireEvent.click(within(rows[0]!).getByRole('button', { name: /Yedek dosyası/ }))
    expect(screen.getByTestId('location-search')).toHaveTextContent('sort=artifact')
    expect(within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getAllByRole('row')[1]!).toHaveTextContent('ArchiveDb')
  })

  it('filters platform shares locally while retaining the tenant URL filter', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/backup-shares')) return [platformShare, { ...testShare, status: 'Expired' }]
      if (path.includes('platform/tenants')) return { items: [{ tenantId: 'tenant-b', name: 'Acme Corp' }], totalCount: 1, pageSize: 100, page: 1 }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })
    renderPlatformSharesPage('/platform/shares?tenantId=tenant-b&status=Expired')
    const table = await screen.findByRole('table', { name: 'Paylaşımlar' })
    expect(within(table).getByText('ProductionDb')).toBeInTheDocument()
    expect(within(table).queryByText('AnalyticsDb')).not.toBeInTheDocument()
    expect(request.mock.calls.filter(([path]) => String(path).includes('platform/backup-shares')).every(([path]) => !String(path).includes('status='))).toBe(true)
    await userEvent.click(screen.getAllByRole('button', { name: /^Durum/ })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: /^Aktif/ }))
    expect(screen.getByTestId('location-search')).toHaveTextContent('tenantId=tenant-b')
    expect(screen.getByTestId('location-search')).toHaveTextContent('status=Active')
    expect(within(screen.getByRole('table', { name: 'Paylaşımlar' })).getByRole('link', { name: 'Acme Corp' })).toHaveAttribute('href', '/platform/tenants/tenant-b')
  })

  it('sorts share cards on narrow screens', async () => {
    setViewport(false)
    request.mockImplementation(async (path: string) => path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare, { ...expiredShare, artifactName: 'ArchiveDb', createdAtUtc: '2026-11-13T12:00:00Z' }])
    renderSharesPage()
    const sort = await screen.findByRole('combobox', { name: 'Sırala' })
    expect(sort).toHaveTextContent('Oluşturulma, azalan')
    await chooseOption(userEvent.setup(), sort, 'Yedek dosyası, azalan')
    expect(screen.getByTestId('location-search')).toHaveTextContent('sort=artifact&dir=desc')
    expect(screen.getAllByRole('heading', { level: 2 })[0]!).toHaveTextContent('ProductionDb')
  })

  it('creates a share from Paylaşılan yedekler screen via CreatePlatformShareDialog', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string, options?: { method?: string; json?: unknown }) => {
      if (options?.method === 'POST') {
        return platformShare
      }
      if (path.includes('platform/backup-shares')) return []
      if (path.includes('platform/tenants')) {
        return {
          items: [{ tenantId: 'tenant-b', name: 'Acme Corp' }],
          totalCount: 1,
          pageSize: 100,
          page: 1,
        }
      }
      if (path.includes('tenants/tenant-b/backup-artifacts')) {
        return {
          items: [testArtifact],
          totalCount: 1,
          page: 1,
          pageSize: 100,
        }
      }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    renderPlatformSharesPage()

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Paylaşım oluştur' })).toBeInTheDocument()
    })

    fireEvent.click(screen.getByRole('button', { name: 'Paylaşım oluştur' }))

    await waitFor(() => {
      expect(screen.getByText('Yeni paylaşım oluştur')).toBeInTheDocument()
    })

    const tenantInput = screen.getByRole('combobox', { name: 'Çalışma alanı' })
    fireEvent.change(tenantInput, { target: { value: 'Acme' } })

    await waitFor(() => {
      expect(screen.getByText('Acme Corp')).toBeInTheDocument()
    })
    fireEvent.click(screen.getByText('Acme Corp'))

    await waitFor(() => {
      expect(screen.getByRole('combobox', { name: 'Yedek dosyası' })).toBeInTheDocument()
    })
    const artifactInput = screen.getByRole('combobox', { name: 'Yedek dosyası' })
    fireEvent.change(artifactInput, { target: { value: 'ProductionDb' } })

    await waitFor(() => {
      expect(screen.getByText(/ProductionDb/)).toBeInTheDocument()
    })
    fireEvent.click(screen.getByText(/ProductionDb/))

    const reasonInput = screen.getByPlaceholderText('Paylaşım gerekçesini yazın')
    fireEvent.change(reasonInput, { target: { value: 'Platform urgent access' } })

    const submitButtons = screen.getAllByRole('button', { name: 'Paylaşım oluştur' })
    fireEvent.click(submitButtons[submitButtons.length - 1]!)

    await waitFor(() => {
      expect(request).toHaveBeenCalledWith(
        'platform/backup-shares',
        expect.objectContaining({
          method: 'POST',
          json: expect.objectContaining({
            tenantId: 'tenant-b',
            artifactId: 'artifact-1',
            durationHours: 24,
            reason: 'Platform urgent access',
          }),
        })
      )
    })
  })

  it('extends active share from Paylaşımlarım', async () => {
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/extend')) {
        return { ...testShare, expiresAtUtc: '2026-11-13T00:00:00Z' }
      }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare]
    })

    renderSharesPage()

    await openActions()
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Süreyi uzat' }))

    await waitFor(() => {
      expect(screen.getByText('Paylaşım süresini uzat')).toBeInTheDocument()
    })

    const select = screen.getByRole('combobox', { name: 'Ek süre' })
    expect(within(select).getAllByRole('option').map((option) => option.textContent)).toEqual(['1 saat', '24 saat'])
    fireEvent.change(select, { target: { value: '24' } })
    fireEvent.submit(select.closest('form')!)

    await waitFor(() => {
      expect(request).toHaveBeenCalledWith(
        'tenants/tenant-a/backup-shares/share-1/extend',
        expect.objectContaining({
          method: 'POST',
          json: { additionalHours: 24 },
        })
      )
    })
  })

  it.each([
    ['72 hours used', '2026-11-14T12:00:00Z', 0],
    ['71 hours used', '2026-11-14T11:00:00Z', 1],
    ['48 hours used', '2026-11-13T12:00:00Z', 2],
    ['24 hours used', '2026-11-12T12:00:00Z', 2],
    ['1 hour used', '2026-11-11T13:00:00Z', 2],
  ])('offers only extensions that stay within 72 hours (%s)', async (_name, expiresAtUtc, optionCount) => {
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [{ ...testShare, expiresAtUtc }]))
    renderSharesPage()
    await screen.findByText('Audit inspection')
    if (optionCount === 0) {
      await openActions()
      expect(screen.queryByRole('menuitem', { name: 'Süreyi uzat' })).not.toBeInTheDocument()
      return
    }
    await openActions()
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Süreyi uzat' }))
    expect(within(await screen.findByRole('combobox', { name: 'Ek süre' })).getAllByRole('option')).toHaveLength(optionCount)
  })

  it('explains the tab in plain Turkish and keeps download attempts in a closed section', async () => {
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare]))
    renderSharesPage()
    expect(await screen.findByText("Platform Yöneticisi'nin bir yedeği süreli indirmesine verdiğiniz izinler. Genellikle destek isterken gerekir.")).toBeInTheDocument()
    expect(screen.getByText('İndirme girişimleri', { selector: 'summary' }).closest('details')).not.toHaveAttribute('open')
  })

  it('revokes active share from Paylaşımlarım', async () => {
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/revoke')) {
        return { ...testShare, status: 'Revoked', revokedAtUtc: '2026-11-11T13:00:00Z' }
      }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare]
    })

    renderSharesPage()

    await openActions()
    await userEvent.click(await screen.findByRole('menuitem', { name: 'İptal et' }))

    await waitFor(() => {
      expect(screen.getByRole('heading', { name: 'Paylaşım iptal edilsin mi?' })).toBeInTheDocument()
    })

    const confirmButtons = screen.getAllByRole('button', { name: 'İptal et' })
    const dialogConfirmBtn = confirmButtons[confirmButtons.length - 1]!
    fireEvent.click(dialogConfirmBtn)

    await waitFor(() => {
      expect(request).toHaveBeenCalledWith(
        'tenants/tenant-a/backup-shares/share-1/revoke',
        expect.objectContaining({
          method: 'POST',
          json: {},
        })
      )
    })
  })

  it('UserAdmin cannot see extend/revoke actions on PlatformAdmin-created share, expired share, or revoked share', async () => {
    permissions.role = 'UserAdmin'
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare, platformAdminShare, expiredShare, revokedShare]))

    renderSharesPage()

    expect(await screen.findAllByRole('button', { name: /^İşlemler/ })).toHaveLength(1)
    expect(screen.queryByRole('button', { name: 'Süreyi uzat' })).not.toBeInTheDocument()
    await openActions()
    expect(await screen.findAllByRole('menuitem')).toHaveLength(2)
  })

  it('PlatformAdmin can see extend/revoke actions on both PlatformAdmin-created and UserAdmin-created shares', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare, platformAdminShare, expiredShare, revokedShare]))

    renderSharesPage()

    expect(await screen.findAllByRole('button', { name: /^İşlemler/ })).toHaveLength(2)
    await openActions(/^İşlemler/, 1)
    expect((await screen.findAllByRole('menuitem')).map(item => item.textContent)).toEqual(['Süreyi uzat', 'İptal et'])
  })

  it('handles refusal on revoke gracefully by displaying error', async () => {
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/revoke')) {
        throw new ApiError(403, { error: 'forbidden' })
      }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : [testShare]
    })

    renderSharesPage()

    await openActions()
    await userEvent.click(await screen.findByRole('menuitem', { name: 'İptal et' }))

    await waitFor(() => {
      expect(screen.getByRole('heading', { name: 'Paylaşım iptal edilsin mi?' })).toBeInTheDocument()
    })

    const confirmButtons = screen.getAllByRole('button', { name: 'İptal et' })
    fireEvent.click(confirmButtons[confirmButtons.length - 1]!)

    await waitFor(() => {
      expect(screen.getByRole('alert')).toBeInTheDocument()
    })
  })

  it('renders download button on Paylaşılan yedekler for active shares and triggers download', async () => {
    permissions.role = 'PlatformAdmin'
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/downloads')) {
        return {
          sessionId: 'session-123',
          downloadUrl: '/api/tenants/tenant-b/backup-artifacts/art-123/downloads/session-123/content',
          filename: 'backup-123.bak',
          checksum: 'abc123',
          sizeBytes: 4096,
          decrypted: true,
        }
      }
      if (path.endsWith('/downloads/session-123')) return { sessionId: 'session-123', state: 'Ready', transferredBytes: 0 }
      if (path.includes('platform/backup-shares')) return [platformShare, expiredShare]
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    renderPlatformSharesPage()

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'İndir' })).toBeInTheDocument()
    })

    fireEvent.click(screen.getByRole('button', { name: 'İndir' }))

    await waitFor(() => {
      expect(click).toHaveBeenCalled()
      expect(screen.getByText('İndirme başlatıldı. Dosya tarayıcınız tarafından kaydediliyor.')).toBeInTheDocument()
    })
    click.mockRestore()
  })

  it('does not navigate to the content link of an agent-direct share; it offers the direct save instead (#270)', async () => {
    permissions.role = 'PlatformAdmin'
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/downloads')) {
        return {
          sessionId: 'session-123',
          downloadUrl: '/api/tenants/tenant-b/backup-artifacts/art-123/downloads/session-123/content',
          filename: 'backup-123.bak',
          checksum: 'abc123',
          sizeBytes: 4096,
          decrypted: false,
          direct: true,
        }
      }
      if (path.endsWith('/downloads/session-123')) return { sessionId: 'session-123', state: 'Ready', transferredBytes: 0 }
      if (path.includes('platform/backup-shares')) return [platformShare]
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })
    renderPlatformSharesPage()
    fireEvent.click(await screen.findByRole('button', { name: 'İndir' }))
    expect(await screen.findByRole('button', { name: 'Dosyayı kaydet' })).toBeInTheDocument()
    expect(click).not.toHaveBeenCalled()
    click.mockRestore()
  })

  it('displays refusal states when download is refused or fails on Paylaşılan yedekler', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/downloads')) {
        throw new ApiError(403, { error: 'share_expired' })
      }
      if (path.includes('platform/backup-shares')) return [platformShare]
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    renderPlatformSharesPage()

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'İndir' })).toBeInTheDocument()
    })

    fireEvent.click(screen.getByRole('button', { name: 'İndir' }))

    await waitFor(() => {
      expect(screen.getByRole('alert')).toHaveTextContent('İndirme yetkisi reddedildi veya paylaşım süresi doldu.')
    })
  })

  it('displays replica unavailable refusal when replica is not downloadable', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/downloads')) {
        throw new ApiError(409, { error: 'replica_unavailable' })
      }
      if (path.includes('platform/backup-shares')) return [platformShare]
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    renderPlatformSharesPage()

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'İndir' })).toBeInTheDocument()
    })

    fireEvent.click(screen.getByRole('button', { name: 'İndir' }))

    await waitFor(() => {
      expect(screen.getByRole('alert')).toHaveTextContent('Kopya şu anda indirme için kullanılamıyor.')
    })
  })

  it('refreshes an open download history after a refused download', async () => {
    permissions.role = 'PlatformAdmin'
    let attempted = false
    request.mockImplementation(async (path: string, options?: { method?: string }) => {
      if (options?.method === 'POST' && path.includes('/downloads')) {
        attempted = true
        throw new ApiError(409, { error: 'replica_unavailable' })
      }
      if (path.includes('platform/backup-shares')) return [platformShare]
      if (path.includes('platform/download-attempts')) return attemptPage(attempted ? [refusedAttempt] : [])
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      return []
    })
    renderPlatformSharesPage()
    fireEvent.click(await screen.findByRole('button', { name: 'İndir' }))
    await waitFor(() => expect(attempted).toBe(true))
    fireEvent.click(screen.getByRole('tab', { name: 'İndirme girişimleri' }))
    expect(await screen.findByText('Reddedildi')).toBeInTheDocument()
  })

  it('opens tenant download history when its sort is in the URL', async () => {
    request.mockImplementation(async (path: string) => path.includes('download-attempts') ? attemptPage([completedAttempt]) : [testShare])
    renderSharesPage('/tenants/tenant-a/backup-shares?attempts-sort=result')
    expect(await screen.findByRole('table', { name: 'İndirme girişimleri' })).toBeVisible()
    expect(screen.getByText('İndirme girişimleri', { selector: 'summary' }).closest('details')).toHaveAttribute('open')
  })

  it('renders tenant download attempt history in Paylaşımlarım for UserAdmin without platform retention controls', async () => {
    permissions.role = 'UserAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('download-attempts')) return path.includes('page=2')
        ? attemptPage([failedAttempt], 30)
        : attemptPage([completedAttempt, refusedAttempt], 30)
      if (path.includes('backup-shares')) return [testShare, revokedShare]
      return []
    })

    renderSharesPage()
    expect(screen.getByText('İndirme girişimleri', { selector: 'summary' }).closest('details')).not.toHaveAttribute('open')
    fireEvent.click(screen.getByText('İndirme girişimleri', { selector: 'summary' }))

    await waitFor(() => {
      expect(screen.getByRole('table', { name: 'Paylaşımlarım' })).toBeInTheDocument()
      expect(screen.getByText('İndirme girişimleri', { selector: 'summary' }).closest('details')).toHaveAttribute('open')
      const history = within(screen.getByRole('table', { name: 'İndirme girişimleri' }))
      expect(history.getByText('Tamamlandı')).toBeInTheDocument()
      expect(history.getByText('Reddedildi')).toBeInTheDocument()
      expect(screen.getByText('Paylaşım iptal edilmiş.')).toBeInTheDocument()
      expect(screen.queryByRole('heading', { name: 'Denetim ve paylaşım geçmişi saklama süresi' })).not.toBeInTheDocument()
    })
    expect(screen.queryByText('share_revoked')).not.toBeInTheDocument()
    const refusal = screen.getByText('Paylaşım iptal edilmiş.').closest<HTMLElement>('tr')!
    await userEvent.click(within(refusal).getByRole('button', { name: /İşlemler/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const details = within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' }))
    expect(details.getByText('share_revoked')).toBeVisible()
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(attemptCalls()[0]!).toBe('tenants/tenant-a/backup-shares/download-attempts?page=1&pageSize=25')

    expect(screen.queryByText(/Dosya sağlama toplamı doğrulaması başarısız/)).not.toBeInTheDocument()
    fireEvent.click(within(screen.getByRole('navigation', { name: 'İndirme girişimi sayfaları' })).getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(screen.getByText(/Dosya sağlama toplamı doğrulaması başarısız/)).toBeInTheDocument())
    expect(attemptCalls().at(-1)).toContain('page=2&pageSize=25')
    expect(within(screen.getByRole('table', { name: 'İndirme girişimleri' })).queryByText('Tamamlandı')).not.toBeInTheDocument()
  })

  it('searches, sorts and filters the download history on the server, apart from the shares list', async () => {
    permissions.role = 'UserAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('download-attempts')) return attemptPage([completedAttempt])
      return [testShare]
    })
    renderSharesPage()
    fireEvent.click(screen.getByText('İndirme girişimleri', { selector: 'summary' }))
    await screen.findByRole('table', { name: 'İndirme girişimleri' })

    fireEvent.change(screen.getByRole('searchbox', { name: 'İndirme girişimi ara' }), { target: { value: 'ayşe' } })
    await waitFor(() => expect(attemptCalls().at(-1)).toBe('tenants/tenant-a/backup-shares/download-attempts?page=1&pageSize=25&search=ay%C5%9Fe'))
    expect(screen.getByRole('searchbox', { name: 'Paylaşım ara' })).toHaveValue('')
    expect(screen.getByTestId('location-search')).toHaveTextContent('attempts-search=ay%C5%9Fe')

    await userEvent.click(screen.getAllByRole('button', { name: 'Sonuç' })[0]!)
    await userEvent.click(await screen.findByRole('button', { name: 'Reddedildi' }))
    await waitFor(() => expect(attemptCalls().at(-1)).toContain('search=ay%C5%9Fe&result=Refused'))
    expect(screen.queryByRole('textbox', { name: 'Paylaşım ID' })).not.toBeInTheDocument()

    expect(within(screen.getByRole('table', { name: 'İndirme girişimleri' })).queryByRole('button', { name: 'Paylaşım' })).not.toBeInTheDocument()
    fireEvent.click(within(screen.getByRole('table', { name: 'İndirme girişimleri' })).getByRole('button', { name: 'Sonuç' }))
    await waitFor(() => expect(attemptCalls().at(-1)).toContain('sort=result&dir=asc'))
    fireEvent.click(within(screen.getByRole('table', { name: 'İndirme girişimleri' })).getByRole('button', { name: 'Sonuç' }))
    await waitFor(() => expect(attemptCalls().at(-1)).toContain('sort=result&dir=desc'))
  })

  it('keeps the download history page size in the URL from the shared footer', async () => {
    permissions.role = 'UserAdmin'
    request.mockImplementation(async (path: string) => path.includes('download-attempts') ? attemptPage([completedAttempt], 60) : [testShare])
    renderSharesPage()
    fireEvent.click(screen.getByText('İndirme girişimleri', { selector: 'summary' }))
    const nav = await screen.findByRole('navigation', { name: 'İndirme girişimi sayfaları' })
    await userEvent.click(within(nav).getByRole('combobox', { name: 'Sayfa boyutu' }))
    await userEvent.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(attemptCalls().at(-1)).toContain('pageSize=50'))
    expect(screen.getByTestId('location-search')).toHaveTextContent('attempts-pageSize=50')
  })

  it('says so when nothing matches the search, and offers to clear it', async () => {
    permissions.role = 'UserAdmin'
    request.mockImplementation(async (path: string) => path.includes('download-attempts') ? attemptPage([]) : [testShare])
    renderSharesPage('/tenants/tenant-a/backup-shares?attempts-search=zzz')
    fireEvent.click(screen.getByText('İndirme girişimleri', { selector: 'summary' }))
    expect(await screen.findByText('Aramanızla eşleşen indirme girişimi yok.')).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    expect(await screen.findByText('Henüz indirme girişimi kaydı yok.')).toBeInTheDocument()
  })

  it('opens filtered platform audit history from a deep link', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/download-attempts')) return attemptPage([failedAttempt])
      if (path.includes('audit-retention')) return { retentionDays: 365 }
      return []
    })
    renderPlatformSharesPage('/platform/shares?result=Failed')
    expect(await screen.findByRole('button', { name: 'Sonuç: Başarısız' })).toBeInTheDocument()
    expect(await screen.findByText(/Dosya sağlama toplamı doğrulaması başarısız/)).toBeVisible()
  })

  it('keeps a share filter from a link without its own field and clears it in one action', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => path.includes('platform/download-attempts') ? attemptPage([failedAttempt]) : [])
    renderPlatformSharesPage('/platform/shares?shareId=share-platform-1')
    expect(await screen.findByText('Bağlantıdan gelen paylaşım, dosya veya kullanıcı filtresi uygulanıyor.')).toBeInTheDocument()
    expect(request.mock.calls.some(([path]) => String(path).includes('download-attempts') && String(path).includes('shareId=share-platform-1'))).toBe(true)
    expect(screen.queryByRole('textbox', { name: 'Paylaşım ID' })).not.toBeInTheDocument()
    expect(screen.queryByRole('columnheader', { name: 'Bitiş' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(screen.queryByText('Bağlantıdan gelen paylaşım, dosya veya kullanıcı filtresi uygulanıyor.')).not.toBeInTheDocument())
  })

  it('counts the workspace picker as a filter on both tabs and clears it with the rest', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/download-attempts')) return attemptPage([])
      if (path.startsWith('platform/tenants/')) return { tenantId: 'tenant-b', name: 'Beta' }
      if (path.startsWith('platform/tenants')) return { items: [], totalCount: 0, page: 1, pageSize: 100 }
      return []
    })
    renderPlatformSharesPage('/platform/shares?tenantId=tenant-b')
    expect(await screen.findByText('Seçilen filtrelere uygun paylaşım bulunamadı.')).toBeInTheDocument()
    fireEvent.click(screen.getAllByRole('button', { name: 'Filtreleri temizle' })[0]!)
    expect(await screen.findByText('Henüz paylaşım yapılmamış.')).toBeInTheDocument()
    cleanup()
    renderPlatformSharesPage('/platform/shares?tab=attempts&tenantId=tenant-b')
    expect(await screen.findByText('Aramanızla eşleşen indirme girişimi yok.')).toBeInTheDocument()
  })

  it('says what to do about a refused download and names the row menu after the file', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => path.includes('platform/download-attempts') ? attemptPage([failedAttempt]) : [])
    renderPlatformSharesPage('/platform/shares?tab=attempts')
    expect(await screen.findByText('Yeni bir indirme başlatın.')).toBeVisible()
    expect(screen.getByRole('button', { name: actionName('İşlemler', 'AnalyticsDb') })).toBeInTheDocument()
  })

  it('opens the platform download history when its search is in the URL', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/download-attempts')) return attemptPage([failedAttempt])
      if (path.includes('audit-retention')) return { retentionDays: 365 }
      return []
    })
    renderPlatformSharesPage('/platform/shares?attempts-search=sağlama')
    expect(await screen.findByRole('searchbox', { name: 'İndirme girişimi ara' })).toHaveValue('sağlama')
  })

  it('renders download attempt history with filters in Paylaşılan yedekler for PlatformAdmin, without the retention setting', async () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string, options?: { method?: string; json?: unknown }) => {
      if (path.includes('platform/settings/audit-retention')) {
        if (options?.method === 'PUT') {
          return {
            retentionDays: 180,
            defaultRetentionDays: 365,
            minRetentionDays: 1,
            maxRetentionDays: 36500,
            updatedAtUtc: '2026-11-12T10:00:00Z',
          }
        }
        return {
          retentionDays: 365,
          defaultRetentionDays: 365,
          minRetentionDays: 1,
          maxRetentionDays: 36500,
          updatedAtUtc: null,
        }
      }
      if (path.includes('platform/download-attempts')) {
        if (path.includes('result=Failed')) return attemptPage([failedAttempt])
        return attemptPage([completedAttempt, refusedAttempt, failedAttempt])
      }
      if (path.includes('platform/backup-shares')) return [platformShare]
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })

    renderPlatformSharesPage('/platform/shares?tab=attempts')

    await waitFor(() => {
      expect(screen.getByText('Paylaşım iptal edilmiş.')).toBeInTheDocument()
      expect(screen.getByText(/Dosya sağlama toplamı doğrulaması başarısız/)).toBeInTheDocument()
      expect(screen.queryByLabelText('Saklama süresi (gün)')).not.toBeInTheDocument()
    })

    const resultSelect = screen.getAllByRole('button', { name: 'Sonuç' })[0]!
    await userEvent.click(resultSelect)
    await userEvent.click(await screen.findByRole('button', { name: 'Başarısız' }))

    await waitFor(() => {
      expect(request).toHaveBeenCalledWith(
        expect.stringContaining('result=Failed'),
        expect.anything()
      )
    })

  })
})

describe('Platform shares page on a phone and accessibility', () => {
  const serve = () => {
    permissions.role = 'PlatformAdmin'
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/backup-shares')) return [platformShare]
      if (path.includes('platform/tenants')) return { items: [], totalCount: 0, pageSize: 100, page: 1 }
      if (path.includes('audit-retention')) return { retentionDays: 365 }
      return path.includes('download-attempts') ? attemptPage([completedAttempt]) : []
    })
  }

  it('keeps shares and history visible but offers no mutation below lg', async () => {
    setViewport(false)
    serve()
    renderPlatformSharesPage()
    expect(await screen.findByText('Platform incident investigation')).toBeInTheDocument()
    for (const name of ['Paylaşım oluştur', 'Saklama süresini kaydet', 'Süreyi uzat', 'İptal et', /^İşlemler/]) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('tab', { name: 'İndirme girişimleri' }))
    expect(await screen.findByRole('tabpanel', { name: 'İndirme girişimleri' })).toBeInTheDocument()
    expect(screen.queryByLabelText('Saklama süresi (gün)')).not.toBeInTheDocument()
  })

  it('has no axe violations', async () => {
    serve()
    renderPlatformSharesPage()
    await screen.findByText('Platform incident investigation')
    expect(await axeViolations(document.body)).toEqual([])
    fireEvent.click(screen.getByRole('tab', { name: 'İndirme girişimleri' }))
    await screen.findByRole('table', { name: 'İndirme girişimleri' })
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('renders AccessDenied when loading platform shares fails with 403', async () => {
    request.mockImplementation(async (path: string) => {
      if (path.includes('platform/backup-shares')) throw new ApiError(403)
      if (path.includes('audit-retention')) return { retentionDays: 365 }
      return path.includes('download-attempts') ? attemptPage([]) : []
    })
    renderPlatformSharesPage()
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Bu alan için yetkiniz yok')
    expect(screen.queryByRole('table', { name: 'Paylaşımlar' })).not.toBeInTheDocument()
  })
})

describe('Backup file shares on a phone', () => {
  it('lists the shares read-only without create, extend or revoke', async () => {
    setViewport(false)
    request.mockImplementation(async (path: string) => {
      if (path.includes('backup-shares') || path.includes('/shares')) return [testShare]
      if (path.includes('repairs')) return []
      if (path.endsWith('backup-artifacts/artifact-1')) return testArtifact
      return path.includes('download-attempts') ? { items: [], totalCount: 0, page: 1, pageSize: 25 } : []
    })
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(<QueryClientProvider client={queryClient}><MemoryRouter initialEntries={['/tenants/tenant-a/artifacts/artifact-1']}><Routes>
      <Route path="/tenants/:tenantId/artifacts/:id" element={<ArtifactActions id="artifact-1" />} />
    </Routes></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByText('Audit inspection')).toBeInTheDocument()
    expect(screen.getByText('Admin Alice')).toBeInTheDocument()
    const card = screen.getByText('Admin Alice').closest('li')
    expect(card).not.toBeNull()
    expect(within(card!).getByText(formatDateTime(testShare.createdAtUtc))).toBeInTheDocument()
    for (const name of ['Paylaş', 'Paylaşım oluştur', 'Süreyi uzat', 'İptal et', /^İşlemler/]) expect(screen.queryByRole('button', { name })).not.toBeInTheDocument()
  })
})

describe('Tenant shares page design language', () => {
  const noAttempts = { items: [], totalCount: 0, page: 1, pageSize: 25 }
  const serve = (shares: BackupShareView[]) => request.mockImplementation(async (path: string) => (path.includes('download-attempts') ? noAttempts : shares))

  it('shows each share status through the shared status badge', async () => {
    serve([testShare, expiredShare, revokedShare])
    renderSharesPage()
    const table = await screen.findByRole('table', { name: 'Paylaşımlarım' })
    expect(within(table).getByText('Aktif').closest('[data-variant]')).toHaveAttribute('data-variant', 'success')
    expect(within(table).getByText('İptal edildi').closest('[data-variant]')).toHaveAttribute('data-variant', 'error')
  })

  it('shows a loading state and then the list', async () => {
    serve([testShare])
    renderSharesPage()
    expect(screen.getByRole('status', { name: 'Paylaşımlarım' })).toBeInTheDocument()
    expect(await screen.findByRole('table', { name: 'Paylaşımlarım' })).toBeInTheDocument()
  })

  it('shows a failed load with a retry that loads the list', async () => {
    let failing = true
    request.mockImplementation(async (path: string) => {
      if (path.includes('download-attempts')) return noAttempts
      if (failing) throw new ApiError(500, { error: 'boom' })
      return [testShare]
    })
    renderSharesPage()
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Veriler alınamadı')
    failing = false
    fireEvent.click(within(alert).getByRole('button', { name: 'Yeniden dene' }))
    expect(await screen.findByRole('table', { name: 'Paylaşımlarım' })).toBeInTheDocument()
  })

  it('shows only the empty state, without filters, when the tenant has no shares', async () => {
    serve([])
    renderSharesPage()
    expect(await screen.findByRole('link', { name: 'Yedek dosyalarını aç' })).toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Paylaşım filtreleri' })).not.toBeInTheDocument()
  })

  it('pages a long share list', async () => {
    serve(Array.from({ length: 30 }, (_, index) => ({ ...testShare, id: `share-${index}`, artifactName: `Db${String(index).padStart(2, '0')}`, createdAtUtc: `2026-11-${String(index + 1).padStart(2, '0')}T12:00:00Z` })))
    renderSharesPage()
    const table = await screen.findByRole('table', { name: 'Paylaşımlarım' })
    expect(within(table).getAllByRole('row')).toHaveLength(26)
    const nav = screen.getByRole('navigation', { name: 'Sayfalama' })
    expect(nav).toHaveTextContent('1-25 / 30 kayıt')
    fireEvent.click(within(nav).getByRole('button', { name: 'Sonraki' }))
    expect(screen.getByTestId('location-search')).toHaveTextContent('page=2')
    expect(within(screen.getByRole('table', { name: 'Paylaşımlarım' })).getAllByRole('row')).toHaveLength(6)
  })

  it('is view-only on a phone: shares and status stay, extend and revoke go', async () => {
    setViewport(false)
    serve([testShare])
    renderSharesPage()
    expect(await screen.findByText('Audit inspection')).toBeInTheDocument()
    expect(screen.getAllByText('Aktif').some(node => node.closest('[data-variant]'))).toBe(true)
    expect(screen.queryByRole('button', { name: 'Süreyi uzat' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'İptal et' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /^İşlemler/ })).not.toBeInTheDocument()
  })

  it('names each row menu after its backup file and keeps destructive revoke behind confirmation', async () => {
    serve([testShare, { ...expiredShare, status: 'Active', artifactName: 'ArchiveDb' }])
    renderSharesPage()
    await openActions(/İşlemler.*ArchiveDb/)
    await userEvent.click(await screen.findByRole('menuitem', { name: 'İptal et' }))
    expect(await screen.findByRole('heading', { name: 'Paylaşım iptal edilsin mi?' })).toBeInTheDocument()
    expect(request.mock.calls.some(([, options]) => (options as { method?: string } | undefined)?.method === 'POST')).toBe(false)
  })

  it('has no detectable accessibility violations on desktop and on a phone', async () => {
    serve([testShare, expiredShare])
    renderSharesPage()
    await screen.findByRole('table', { name: 'Paylaşımlarım' })
    const desktop = await axe.run(document.body, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(desktop.violations).toEqual([])
    cleanup()
    setViewport(false)
    renderSharesPage()
    await screen.findByText('Audit inspection')
    const phone = await axe.run(document.body, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(phone.violations).toEqual([])
  })
  it('offers no share download below 1024 px', async () => {
    permissions.role = 'PlatformAdmin'
    serve([platformAdminShare])
    setViewportWidth(1023)
    renderSharesPage()
    await screen.findByText('Audit inspection')
    expect(screen.queryByRole('button', { name: 'İndir' })).not.toBeInTheDocument()
    expect(request.mock.calls.some(([path]) => String(path).includes('downloads'))).toBe(false)
    setViewportWidth(1440)
  })
})
