import { AuthContext, type AuthContextValue } from '@/features/auth/auth-context'
import { act, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { render } from '@/test/render'
import { apiRequest } from '@/lib/api/client'
import * as clientModule from '@/lib/api/client'
import { InAppNotifications } from './in-app'
import { axeViolations } from '@/test/axe'
import { formatDateTime } from '@/lib/format'
import { changeLanguage } from '@/lib/i18n/runtime'
import type { InAppNotification } from './types'
import { setViewportWidth } from '@/test/viewport'

const hub = vi.hoisted(() => ({
  received: undefined as ((notification: InAppNotification) => void) | undefined,
  reconnected: undefined as (() => void) | undefined,
  start: vi.fn().mockResolvedValue(undefined),
  stop: vi.fn().mockResolvedValue(undefined),
}))
vi.mock('@microsoft/signalr', () => ({
  HubConnectionBuilder: class {
    withUrl() { return this }
    withAutomaticReconnect() { return this }
    build() { return { start: hub.start, stop: hub.stop, on: (_: string, callback: typeof hub.received) => { hub.received = callback }, onreconnected: (callback: typeof hub.reconnected) => { hub.reconnected = callback }, onclose: vi.fn() } }
  },
}))
vi.mock('@/lib/api/client', async (importOriginal) => ({ ...(await importOriginal<typeof clientModule>()), apiRequest: vi.fn() }))

const first: InAppNotification = { id: '1', eventId: 'event-1', type: 'backup_failed', subjectName: 'Sunucu A', occurredAt: '2026-01-01T12:00:00Z', readAt: null, recognizedAt: null, severity: 'critical', phase: 'raised', facts: { code: 'timeout', agentName: 'prod-pc', runId: 'run-9' }, tenantId: 'tenant-a', subjectKind: 'backup_job', subjectId: 'job-1' }
const second: InAppNotification = { ...first, id: '2', eventId: 'event-2', subjectName: 'Sunucu B' }
let records: InAppNotification[]

beforeEach(() => {
  records = [first]
  hub.received = undefined
  hub.reconnected = undefined
  vi.mocked(apiRequest).mockReset().mockImplementation(async (path) => {
    if (path === 'notifications/in-app') return [...records] as never
    if (path.endsWith('/read')) { records = records.map((record) => record.id === path.split('/')[2] ? { ...record, readAt: '2026-01-02T00:00:00Z' } : record); return undefined as never }
    if (path.endsWith('/recognize')) { records = records.map((record) => record.id === path.split('/')[2] ? { ...record, readAt: record.readAt ?? '2026-01-02T00:00:00Z', recognizedAt: '2026-01-02T00:00:00Z' } : record); return undefined as never }
    if (path.startsWith('auth/sessions/')) return undefined as never
    throw new Error('Unexpected request')
})
  })

let unmountAll = () => undefined as void
function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const view = render(<QueryClientProvider client={client}><InAppNotifications userId="user-a" /></QueryClientProvider>)
  unmountAll = view.unmount
  return view
}

describe('in-app notifications', () => {
  it('closes on Escape and on an outside click, returns focus to the button, and is not a live region', async () => {
    const user = userEvent.setup()
    render(<QueryClientProvider client={new QueryClient()}><button>dışarısı</button><InAppNotifications userId="user-a" /></QueryClientProvider>)
    const trigger = await screen.findByRole('button', { name: /Bildirimler/ })
    await user.click(trigger)
    const panel = await screen.findByRole('dialog', { name: 'Bildirimler' })
    expect(panel.querySelector('[aria-live]')).toBeNull()
    await user.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(trigger).toHaveFocus()
    await user.click(trigger)
    await screen.findByRole('dialog', { name: 'Bildirimler' })
    await user.click(screen.getByRole('button', { name: 'dışarısı' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  })

  it('shows a security notification as mandatory, with no control to switch it off', async () => {
    records = [{ ...first, type: 'security_suspicious_login', subjectName: 'Account security' }]
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    const panel = await screen.findByRole('dialog', { name: 'Bildirimler' })
    expect(within(panel).getByText('Hesap güvenliği')).toBeInTheDocument()
    expect(within(panel).getByText(/Şüpheli giriş etkinliği/)).toBeInTheDocument()
    expect(within(panel).getByText('Zorunlu güvenlik bildirimi')).toBeInTheDocument()
    expect(within(panel).queryByRole('checkbox')).not.toBeInTheDocument()
    expect(within(panel).queryByRole('switch')).not.toBeInTheDocument()
    expect(within(panel).getAllByRole('button').map((button) => button.getAttribute('aria-label') ?? button.textContent?.split('Şüpheli giriş')[0])).toEqual(['Tümünü okundu işaretle', 'Hesap güvenliği', 'Okundu olarak işaretle: Hesap güvenliği'])
  })

  it('loads the durable list and marks a notification as read', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    expect(await screen.findByText('Sunucu A')).toBeInTheDocument()
    records = [{ ...first, readAt: '2026-01-01T12:05:00Z' }]
    await user.click(screen.getByRole('button', { name: 'Okundu olarak işaretle: Sunucu A' }))
    await waitFor(() => expect(screen.queryByText('Okunmamış')).not.toBeInTheDocument())
    expect(apiRequest).toHaveBeenCalledWith('notifications/in-app/1/read', { method: 'POST' })
    expect(screen.queryByRole('button', { name: /Okundu olarak işaretle/ })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Tümünü okundu işaretle' })).not.toBeInTheDocument()
  })

  it('shows real-time arrivals once and reloads the durable list on reconnect', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await screen.findByText('Sunucu A')
    records = [second, first]
    act(() => { hub.received?.(second); hub.received?.(second) })
    expect(await screen.findByText('Sunucu B')).toBeInTheDocument()
    expect(screen.getAllByText('Sunucu B')).toHaveLength(1)
    records = [first]
    act(() => hub.reconnected?.())
    await waitFor(() => expect(screen.queryByText('Sunucu B')).not.toBeInTheDocument())
  })

  it('keeps unread state when marking read fails', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await screen.findByText('Sunucu A')
    vi.mocked(apiRequest).mockImplementation(async (path) => {
      if (path === 'notifications/in-app') return [...records] as never
      throw new Error('Network error')
    })
    await user.click(screen.getByRole('button', { name: 'Okundu olarak işaretle: Sunucu A' }))
    expect(await within(screen.getByRole('dialog', { name: 'Bildirimler' })).findByRole('alert')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Okundu olarak işaretle: Sunucu A' })).toBeInTheDocument()
  })

  it('displays share notification labels and opens a panel linking to the related share screen for UserAdmin and PlatformAdmin', async () => {
    const user = userEvent.setup()
    records = [
      { ...first, id: 'share-n1', eventId: 'ev-1', type: 'backup_share_created', subjectName: 'ProductionDb', readAt: null, tenantId: 'tenant-a', subjectKind: 'backup_share', subjectId: 'share-1', severity: 'info', facts: {} },
      { ...first, id: 'share-n2', eventId: 'ev-2', type: 'backup_share_extended', subjectName: 'AnalyticsDb', occurredAt: '2026-01-01T13:00:00Z', readAt: null, tenantId: 'tenant-a', subjectKind: 'backup_share', subjectId: 'share-2', severity: 'info', facts: {} },
      { ...first, id: 'share-n3', eventId: 'ev-3', type: 'backup_share_revoked', subjectName: 'ArchiveDb', occurredAt: '2026-01-01T14:00:00Z', readAt: null, tenantId: 'tenant-a', subjectKind: 'backup_share', subjectId: 'share-3', severity: 'info', facts: {} },
    ]
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    const { unmount } = render(
      <AuthContext.Provider value={{ user: { userId: 'user-a', displayName: 'Alice', role: 'UserAdmin', isPlatformAdmin: false } } as AuthContextValue}>
        <QueryClientProvider client={client}><InAppNotifications userId="user-a" /></QueryClientProvider>
      </AuthContext.Provider>
    )
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    expect(await screen.findByText(/Paylaşım oluşturuldu/)).toBeInTheDocument()
    expect(screen.getByText(/Paylaşım süresi uzatıldı/)).toBeInTheDocument()
    expect(screen.getByText(/Paylaşım iptal edildi/)).toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: /^ProductionDb/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Paylaşım oluşturuldu' })
    expect(screen.queryByRole('dialog', { name: 'Bildirimler' })).not.toBeInTheDocument()
    expect(within(sheet).getByRole('link', { name: 'Paylaşımlara git' })).toHaveAttribute('href', '/tenants/tenant-a/backup-shares')
    expect(within(sheet).getByText('ProductionDb')).toBeInTheDocument()
    await user.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Paylaşım oluşturuldu' })).not.toBeInTheDocument())
    expect(screen.getByRole('button', { name: /Bildirimler/ })).toHaveFocus()
    unmount()

    const platformClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(
      <AuthContext.Provider value={{ user: { userId: 'pa-1', displayName: 'Peter', role: 'PlatformAdmin', isPlatformAdmin: true } } as AuthContextValue}>
        <QueryClientProvider client={platformClient}><InAppNotifications userId="pa-1" /></QueryClientProvider>
      </AuthContext.Provider>
    )
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^ProductionDb/ }))
    const platformSheet = await screen.findByRole('dialog', { name: 'Paylaşım oluşturuldu' })
    expect(within(platformSheet).getByRole('link', { name: 'Paylaşımlara git' })).toHaveAttribute('href', '/platform/shares')
  })

  it('labels a demo request notification and opens a panel linking a PlatformAdmin to the demo requests page', async () => {
    const user = userEvent.setup()
    records = [{ ...first, id: 'demo-n1', type: 'demo_request_created', subjectName: 'Acme A.Ş.', tenantId: null, subjectKind: 'demo_request', subjectId: 'demo-1', severity: 'info', facts: {} }]
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    render(
      <AuthContext.Provider value={{ user: { userId: 'pa-1', displayName: 'Peter', role: 'PlatformAdmin', isPlatformAdmin: true } } as AuthContextValue}>
        <QueryClientProvider client={client}><InAppNotifications userId="pa-1" /></QueryClientProvider>
      </AuthContext.Provider>
    )
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    expect(await screen.findByText('Yeni demo talebi')).toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: /^Acme A\.Ş\./ }))
    const sheet = await screen.findByRole('dialog', { name: 'Yeni demo talebi' })
    expect(within(sheet).getByRole('link', { name: 'Demo taleplerine git' })).toHaveAttribute('href', '/platform/demo-requests')
  })

  it('lists every notification newest first whatever its type or read state, marks all as read, and shows the unread count', async () => {
    const user = userEvent.setup()
    const at = (hour: number) => `2026-01-01T${String(hour).padStart(2, '0')}:00:00Z`
    records = [
      { ...first, id: 'a', type: 'backup_share_created', subjectName: 'Paylasim', occurredAt: at(11) },
      { ...first, id: 'b', type: 'backup_failed', subjectName: 'Okunmus yeni', occurredAt: at(14), readAt: at(15) },
      { ...first, id: 'c', type: 'backup_stale', subjectName: 'Eski uyari', occurredAt: at(9) },
      { ...first, id: 'd', type: 'agent_offline', subjectName: 'Kritik', occurredAt: at(12) },
    ]
    mount()
    expect(await screen.findByRole('button', { name: 'Bildirimler 3 okunmamış' })).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: /Bildirimler/ }))
    const panel = await screen.findByRole('dialog', { name: 'Bildirimler' })
    const order = () => within(panel).getAllByRole('listitem').map((li) => ['Okunmus yeni', 'Kritik', 'Paylasim', 'Eski uyari'].find((name) => li.textContent?.includes(name)))
    expect(order()).toEqual(['Okunmus yeni', 'Kritik', 'Paylasim', 'Eski uyari'])
    expect(within(panel).getAllByText('Okunmamış')).toHaveLength(3)
    records = records.map((item) => ({ ...item, readAt: item.readAt ?? at(16) }))
    await user.click(within(panel).getByRole('button', { name: 'Tümünü okundu işaretle' }))
    await waitFor(() => expect(within(panel).queryByText('Okunmamış')).not.toBeInTheDocument())
    expect(order()).toEqual(['Okunmus yeni', 'Kritik', 'Paylasim', 'Eski uyari'])
    for (const id of ['a', 'c', 'd']) expect(apiRequest).toHaveBeenCalledWith(`notifications/in-app/${id}/read`, { method: 'POST' })
    expect(apiRequest).not.toHaveBeenCalledWith('notifications/in-app/b/read', { method: 'POST' })
  })

  it('opens a panel for job, connection and agent notifications linking to their screens, and marks the item read on open', async () => {
    const user = userEvent.setup()
    const base = { ...first, tenantId: 'tenant-a' }
    records = [
      { ...base, id: 'j', subjectName: 'Gece yedegi', subjectKind: 'backup_job', subjectId: 'job-1' },
      { ...base, id: 'c', type: 'storage_capacity_critical', subjectName: 'Depo', subjectKind: 'storage_connection', subjectId: 'conn-1', severity: 'critical', facts: { percent: '93' } },
      { ...base, id: 'g', type: 'agent_offline', subjectName: 'host-1', subjectKind: 'agent', subjectId: 'agent-1', facts: { minutes: '45' } },
    ]
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Gece yedegi/ }))
    const jobSheet = await screen.findByRole('dialog', { name: 'Yedekleme başarısız' })
    expect(within(jobSheet).getByRole('link', { name: 'Yedek işine git' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-1')
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('notifications/in-app/j/read', { method: 'POST' }))
    await user.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Yedekleme başarısız' })).not.toBeInTheDocument())
    await user.click(screen.getByRole('button', { name: /Bildirimler/ }))
    await user.click(screen.getByRole('button', { name: /^Depo/ }))
    const connectionSheet = await screen.findByRole('dialog', { name: 'Depolama kapasitesi kritik' })
    expect(within(connectionSheet).getByRole('link', { name: 'Depolama bağlantısına git' })).toHaveAttribute('href', '/tenants/tenant-a/storage/connections/conn-1')
    await user.keyboard('{Escape}')
    await user.click(screen.getByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^host-1/ }))
    const agentSheet = await screen.findByRole('dialog', { name: 'Yedekleme bilgisayarı çevrimdışı' })
    expect(within(agentSheet).getByRole('link', { name: 'Bilgisayara git' })).toHaveAttribute('href', '/tenants/tenant-a/agents/agent-1')
  })

  it('shows what happened, when and where from for a failed backup, with no read-state row, and passes axe', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Sunucu A/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Yedekleme başarısız' })
    expect(within(sheet).getByText('Zaman')).toBeInTheDocument()
    expect(within(sheet).getByText('prod-pc')).toBeInTheDocument()
    expect(within(sheet).getByText('Yedek işi')).toBeInTheDocument()
    expect(within(sheet).getAllByText(/zaman aşımı/i).length).toBeGreaterThan(0)
    expect(within(sheet).queryByText('Okunmadı')).not.toBeInTheDocument()
    expect(within(sheet).getByRole('link', { name: 'Yedek işine git' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs/job-1')
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('notifications/in-app/1/read', { method: 'POST' }))
    expect(await axeViolations(sheet)).toEqual([])
  })

  it('shows IP and device for a suspicious login and recognizes the sign-in at 1024 px', async () => {
    const user = userEvent.setup()
    setViewportWidth(1024)
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    expect(within(sheet).getByText('IP adresi')).toBeInTheDocument()
    expect(within(sheet).getByText('85.105.22.14')).toBeInTheDocument()
    expect(within(sheet).getByText('Cihaz')).toBeInTheDocument()
    const recognize = within(sheet).getByRole('button', { name: 'Bu bendim' })
    expect(recognize).toBeInTheDocument()
    expect(within(sheet).getByRole('link', { name: 'Oturumlara git' })).toHaveAttribute('href', '/account/sessions')
    await user.click(recognize)
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('notifications/in-app/s1/recognize', { method: 'POST' }))
    await waitFor(() => expect(within(sheet).queryByRole('button', { name: 'Bu bendim' })).not.toBeInTheDocument())
    expect(within(sheet).getByText('Sizin tarafınızdan onaylandı')).toBeInTheDocument()
  })

  it('marks a notification read on open at 1023 px but hides recognize and bulk read changes', async () => {
    setViewportWidth(1023)
    const user = userEvent.setup()
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    vi.mocked(apiRequest).mockImplementation(async (path) => {
      if (path === 'notifications/in-app') return [...records] as never
      if (path.endsWith('/read')) return undefined as never
      if (path === 'auth/sessions') return [{ id: 'session-9', device: 'Mozilla/5.0 Chrome', ipAddress: '85.105.22.14', lastActivityAt: '2026-01-01T12:00:00Z', isCurrent: false }] as never
      if (path.startsWith('auth/sessions/')) return undefined as never
      throw new Error('Unexpected request')
    })
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    const panel = await screen.findByRole('dialog', { name: 'Bildirimler' })
    expect(within(panel).queryByRole('button', { name: 'Tümünü okundu işaretle' })).not.toBeInTheDocument()
    expect(within(panel).queryByRole('button', { name: /Okundu olarak işaretle/ })).not.toBeInTheDocument()
    await user.click(within(panel).getByRole('button', { name: /^Hesap güvenliği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('notifications/in-app/s1/read', { method: 'POST' }))
    expect(within(sheet).queryByRole('button', { name: 'Bu bendim' })).not.toBeInTheDocument()
    await user.click(within(sheet).getByRole('button', { name: 'Oturumu sonlandır' }))
    const confirmTitle = await screen.findByText('Oturum sonlandırılsın mı?')
    const confirm = confirmTitle.closest('[role="alertdialog"], [role="dialog"]') as HTMLElement
    await user.click(within(confirm).getByRole('button', { name: 'Oturumu sonlandır' }))
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('auth/sessions/session-9', { method: 'DELETE' }))
  })

  it('signs out the suspicious session only after confirmation', async () => {
    const user = userEvent.setup()
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    vi.mocked(apiRequest).mockImplementation(async (path) => {
      if (path === 'notifications/in-app') return [...records] as never
      if (path === 'auth/sessions') return [{ id: 'session-9', device: 'Mozilla/5.0 Chrome', ipAddress: '85.105.22.14', lastActivityAt: '2026-01-01T12:00:00Z', isCurrent: false }] as never
      if (path.endsWith('/read')) return undefined as never
      if (path.startsWith('auth/sessions/')) return undefined as never
      throw new Error('Unexpected request')
    })
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    await user.click(within(sheet).getByRole('button', { name: 'Oturumu sonlandır' }))
    const confirmTitle = await screen.findByText('Oturum sonlandırılsın mı?', {}, { timeout: 5000 })
    const confirm = confirmTitle.closest('[role="alertdialog"], [role="dialog"]') as HTMLElement
    expect(confirm).not.toBeNull()
    expect(apiRequest).not.toHaveBeenCalledWith('auth/sessions/session-9', { method: 'DELETE' })
    await user.click(within(confirm).getByRole('button', { name: 'Oturumu sonlandır' }))
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('auth/sessions/session-9', { method: 'DELETE' }))
  })

  it('keeps the decision and its time across reopen and reload, with both actions gone', async () => {
    const user = userEvent.setup()
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, recognizedAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    let sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    await user.click(within(sheet).getByRole('button', { name: 'Bu bendim' }))
    await waitFor(() => expect(within(sheet).queryByRole('button', { name: 'Bu bendim' })).not.toBeInTheDocument())
    expect(within(sheet).queryByRole('button', { name: 'Oturumu sonlandır' })).not.toBeInTheDocument()
    expect(within(sheet).getByText('Sizin tarafınızdan onaylandı')).toBeInTheDocument()
    expect(within(sheet).getByText(formatDateTime('2026-01-02T00:00:00Z'))).toBeInTheDocument()
    await user.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    await user.click(screen.getByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    expect(within(sheet).queryByRole('button', { name: 'Bu bendim' })).not.toBeInTheDocument()
    unmountAll()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    expect(within(sheet).getByText('Sizin tarafınızdan onaylandı')).toBeInTheDocument()
    expect(within(sheet).queryByRole('button', { name: 'Bu bendim' })).not.toBeInTheDocument()
  })

  it('keeps the actions and shows a retryable error when the decision request fails', async () => {
    const user = userEvent.setup()
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, recognizedAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    vi.mocked(apiRequest).mockImplementation(async (path) => {
      if (path === 'notifications/in-app') return [...records] as never
      if (path.endsWith('/read')) return undefined as never
      if (path.endsWith('/recognize')) throw new Error('Sunucuya ulaşılamadı')
      throw new Error('Unexpected request')
    })
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    await user.click(within(sheet).getByRole('button', { name: 'Bu bendim' }))
    expect(await within(sheet).findByText(/Sunucuya ulaşılamadı/)).toBeInTheDocument()
    const recognize = within(sheet).getByRole('button', { name: 'Bu bendim' })
    expect(recognize).toBeEnabled()
    await user.click(recognize)
    await waitFor(() => expect(vi.mocked(apiRequest).mock.calls.filter(([path]) => String(path).endsWith('/recognize'))).toHaveLength(2))
  })

  it('slides the panel in and drops the animation under prefers-reduced-motion', async () => {
    const user = userEvent.setup()
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, recognizedAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    expect(sheet).toHaveClass('data-open:animate-in', 'data-open:slide-in-from-right', 'motion-reduce:animate-none')
  })

  it('shows both sizes for a backup size warning', async () => {
    const user = userEvent.setup()
    records = [{ ...first, type: 'backup_size_small', subjectName: 'Gece yedeği', subjectKind: 'backup_job', subjectId: 'job-3', severity: 'warning', facts: { sizeBytes: '4000000000', previousSizeBytes: '10000000000' } }]
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Gece yedeği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Yedek beklenenden çok küçük' })
    expect(within(sheet).getByText('"Gece yedeği" işinin yeni tam yedeği 4 GB boyutunda; önceki tam yedek 10 GB boyutundaydı.')).toBeInTheDocument()
    unmountAll()
  })

  it('gives every notification type a related-page target in the panel', async () => {
    const user = userEvent.setup()
    const cases: [string, string, string, string][] = [
      ['backup_stale', 'backup_job', 'job-2', '/tenants/tenant-a/backup-jobs/job-2'],
      ['backup_size_small', 'backup_job', 'job-3', '/tenants/tenant-a/backup-jobs/job-3'],
      ['replica_degraded', 'backup_job', 'job-4', '/tenants/tenant-a/backup-jobs/job-4'],
      ['quota_critical', 'quota', 'tenant-a', '/tenants/tenant-a'],
      ['backup_deletion_warning', 'tenant', 'tenant-a', '/tenants/tenant-a/backup-runs'],
      ['test', 'channel', 'chan-1', '/tenants/tenant-a/settings'],
      ['recipient_verification', 'channel', 'chan-2', '/tenants/tenant-a/settings'],
      ['security_password_changed', 'user_security', 'user-a', '/tenants/tenant-a/settings/security'],
    ]
    for (const [type, subjectKind, subjectId, href] of cases) {
      records = [{ ...first, id: `id-${type}`, type, subjectName: `Konu ${type}`, tenantId: 'tenant-a', subjectKind, subjectId, severity: 'warning', facts: {} }]
      mount()
      await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
      await user.click(await screen.findByRole('button', { name: type.startsWith('security_') ? /^Hesap güvenliği/ : new RegExp(`^Konu ${type}`) }))
      const sheet = await screen.findAllByRole('dialog')
      const detail = sheet.find((dialog) => within(dialog).queryByRole('link', { name: /git$/ }))
      expect(detail, type).toBeDefined()
      expect(within(detail!).getByRole('link', { name: /git$/ })).toHaveAttribute('href', href)
      unmountAll()
    }
  })

  it('shows an empty state, and an error state with a retry that recovers', async () => {
    const user = userEvent.setup()
    records = []
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    expect(await screen.findByText('Henüz bildiriminiz yok.')).toBeInTheDocument()
    expect(screen.getByText('Henüz bildiriminiz yok.').parentElement!.querySelector('svg')).toBeNull()
    expect(screen.queryByRole('button', { name: 'Tümünü okundu işaretle' })).not.toBeInTheDocument()
    unmountAll()

    vi.mocked(apiRequest).mockImplementation(async () => { throw new Error('Network error') })
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    const panel = await screen.findByRole('dialog', { name: 'Bildirimler' })
    expect(await within(panel).findByRole('alert')).toBeInTheDocument()
    records = [first]
    vi.mocked(apiRequest).mockImplementation(async (path) => (path === 'notifications/in-app' ? [...records] : undefined) as never)
    await user.click(within(panel).getByRole('button', { name: 'Yeniden dene' }))
    expect(await within(panel).findByText('Sunucu A')).toBeInTheDocument()
  })

  it('shows relative time with the exact time in a tooltip', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    const time = (await screen.findByText('Sunucu A')).closest('li')!.querySelector('time')!
    expect(time).toHaveAttribute('datetime', first.occurredAt)
    expect(time.textContent).toMatch(/önce/)
    expect(time.getAttribute('title')).toBeTruthy()
  })

  it('ends the suspicious session from the panel at 1023 px after confirmation', async () => {
    setViewportWidth(1023)
    const user = userEvent.setup()
    records = [{ ...first, id: 's1', type: 'security_suspicious_login', subjectName: 'Account security', severity: 'warning', facts: { sessionId: 'session-9', ipAddress: '85.105.22.14', device: 'Mozilla/5.0 Chrome' }, readAt: null, recognizedAt: null, subjectKind: 'user_security', subjectId: 'user-a', tenantId: null }]
    vi.mocked(apiRequest).mockImplementation(async (path) => {
      if (path === 'notifications/in-app') return [...records] as never
      if (path === 'auth/sessions') return [{ id: 'session-9', device: 'Mozilla/5.0 Chrome', ipAddress: '85.105.22.14', lastActivityAt: '2026-01-01T12:00:00Z', isCurrent: false }] as never
      if (path.endsWith('/read')) return undefined as never
      if (path.startsWith('auth/sessions/')) return undefined as never
      throw new Error('Unexpected request')
    })
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Hesap güvenliği/ }))
    const sheet = await screen.findByRole('dialog', { name: 'Şüpheli giriş etkinliği' })
    await user.click(within(sheet).getByRole('button', { name: 'Oturumu sonlandır' }))
    const confirmTitle = await screen.findByText('Oturum sonlandırılsın mı?')
    const confirm = confirmTitle.closest('[role="alertdialog"], [role="dialog"]') as HTMLElement
    await user.click(within(confirm).getByRole('button', { name: 'Oturumu sonlandır' }))
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('auth/sessions/session-9', { method: 'DELETE' }))
  })
  it('opens the detail from anywhere on a notification row with one row control', async () => {
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    const panel = await screen.findByRole('dialog', { name: 'Bildirimler' })
    const row = within(panel).getByRole('button', { name: /^Sunucu A/ }).closest('li')!
    expect(within(row).getAllByRole('button').map((button) => button.getAttribute('aria-label') ?? button.textContent)).toEqual([expect.stringMatching(/^Sunucu A/), 'Okundu olarak işaretle: Sunucu A'])
    await user.click(within(row).getByText('Yedekleme başarısız'))
    expect(await screen.findByRole('dialog', { name: 'Yedekleme başarısız' })).toBeInTheDocument()
  })

  it.each([
    ['FileAccessDenied', 'yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı', 'a file or folder to back up could not be read because of missing permissions'],
    ['FileLocked', 'yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı', 'a file to back up could not be read because another program is using it'],
    ['FileBackupFailed', 'dosya yedekleme işlemi tamamlanamadı', 'the file backup could not be completed'],
    ['StagingInvalid', 'yedekleme programının geçici klasörüne yazılamadı', "could not write to the backup program's temporary folder"],
    ['StagingDiskFull', 'yedekleme bilgisayarının geçici klasöründe yer kalmadı', "there is no space left in the backup computer's temporary folder"],
  ])('renders file backup failure reason %s in Turkish and English', async (code, expectedTr, expectedEn) => {
    const user = userEvent.setup()
    records = [{ ...first, id: `file-${code}`, facts: { code, agentName: 'prod-pc', runId: 'run-9' } }]
    mount()
    await user.click(await screen.findByRole('button', { name: /Bildirimler/ }))
    await user.click(await screen.findByRole('button', { name: /^Sunucu A/ }))
    const sheetTr = await screen.findByRole('dialog', { name: 'Yedekleme başarısız' })
    expect(within(sheetTr).getByText(expectedTr)).toBeInTheDocument()
    expect(await axeViolations(sheetTr)).toEqual([])
    unmountAll()

    changeLanguage('en')
    try {
      mount()
      await user.click(await screen.findByRole('button', { name: /Notifications/ }))
      await user.click(await screen.findByRole('button', { name: /^Sunucu A/ }))
      const sheetEn = await screen.findByRole('dialog', { name: 'Backup failed' })
      expect(within(sheetEn).getByText(expectedEn)).toBeInTheDocument()
    } finally {
      changeLanguage('tr')
    }
  })
})
