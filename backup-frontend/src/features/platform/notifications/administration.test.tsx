import { screen, within, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as clientModule from '@/lib/api/client'
import { apiRequest } from '@/lib/api/client'
import { renderPlatform } from '@/features/platform/test-utils'
import { actionName } from '@/lib/accessible-name'
import { setViewport } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { NotificationAdministration } from './administration'
import { PlatformNotificationTransportsPage } from '@/pages/platform/platform-notification-transports-page'

vi.mock('@/lib/api/client', async (importOriginal) => ({ ...(await importOriginal<typeof clientModule>()), apiRequest: vi.fn() }))

const delivery = { id: 'delivery-1', tenantId: 'tenant-1', eventType: 'backup_failed', subjectName: 'Sunucu A', channelKind: 'email', channelName: 'E-posta', targetDisplay: 'a***@example.com', attempts: 5, nextAttemptAt: null as string | null, errorCode: 'delivery_failed', createdAt: '2026-01-01T12:00:00Z' }
let items: typeof delivery[]
let total = 1
let retentionDays = 90

beforeEach(() => {
  items = [delivery]
  total = 1
  vi.mocked(apiRequest).mockReset().mockImplementation(async (path, options) => {
    if (path.startsWith('platform/notifications/deliveries/failed')) return { items, totalCount: items.length ? total : 0, page: 1, pageSize: 25 } as never
    if (path === 'platform/notifications/deliveries/delivery-1/retry') { items = []; return undefined as never }
    if (path === 'platform/notifications/history-retention') {
      const json = options?.json
      if (json && typeof json === 'object' && 'retentionDays' in json && typeof json.retentionDays === 'number') retentionDays = json.retentionDays
      return { retentionDays } as never
    }
    if (path === 'platform/notification-transports') return { email: { enabled: false, configured: false, host: null, port: null, security: 'starttls', username: null, fromAddress: null, fromName: null, hasSecret: false, secretUpdatedAt: null, updatedAt: null }, sms: null } as never
    throw new Error('Unexpected request')
  })
})


describe('notification administration', () => {
  it('lists failures and retries a delivery', async () => {
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    expect(await screen.findByText(/Sunucu A/)).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: /İşlemler/ }))
    await user.click(await screen.findByRole('menuitem', { name: 'Gönderimi yeniden dene' }))
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('platform/notifications/deliveries/delivery-1/retry', { method: 'POST' }))
    await waitFor(() => expect(screen.queryByText(/Sunucu A/)).not.toBeInTheDocument())
  })

  it('validates and saves retention independently of audit history', async () => {
    const user = userEvent.setup()
    const open = () => user.click(screen.getByRole('button', { name: actionName('Değiştir', 'Bildirim geçmişi saklama süresi') }))
    const { unmount } = renderPlatform(<PlatformNotificationTransportsPage />)
    expect(await screen.findByText('90 gün')).toBeInTheDocument()
    await open()
    const input = await screen.findByLabelText('Saklama süresi (gün)')
    expect(input).toHaveValue(90)
    await user.clear(input)
    await user.type(input, '0')
    expect(screen.getByRole('button', { name: 'Saklama süresini kaydet' })).toBeDisabled()
    await user.clear(input)
    await user.type(input, '120')
    await user.click(screen.getByRole('button', { name: 'Saklama süresini kaydet' }))
    await waitFor(() => expect(apiRequest).toHaveBeenCalledWith('platform/notifications/history-retention', { method: 'PUT', json: { retentionDays: 120 } }))
    expect(await screen.findByText('Saklama süresi kaydedildi.')).toBeInTheDocument()
    unmount()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await screen.findByText('120 gün')
    await open()
    expect(screen.getByLabelText('Saklama süresi (gün)')).toHaveValue(120)
  })

  it('shows the full event and address of a cut row in its details', async () => {
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    await user.click(screen.getByRole('button', { name: /İşlemler/ }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const panel = within(await screen.findByRole('dialog'))
    expect(panel.getByText(/Sunucu A · .*(Yedekleme|Backup)/)).toBeInTheDocument()
    expect(panel.getByText(/E-posta · a\*\*\*@example\.com/)).toBeInTheDocument()
  })

  it('preserves a failed delivery and reports a failed retry', async () => {
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    vi.mocked(apiRequest).mockRejectedValue(new Error('Network error'))
    await user.click(screen.getByRole('button', { name: /İşlemler/ }))
    await user.click(await screen.findByRole('menuitem', { name: 'Gönderimi yeniden dene' }))
    expect(await screen.findByRole('alert')).toBeInTheDocument()
    expect(screen.getByText(/Sunucu A/)).toBeInTheDocument()
  })

  it('searches, sorts and pages the failed deliveries through the query', async () => {
    total = 45
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    expect(apiRequest).toHaveBeenCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=25', expect.anything())
    await user.type(screen.getByRole('searchbox', { name: 'Gönderim ara' }), 'smtp')
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=25&search=smtp', expect.anything()))
    await user.click(screen.getByRole('button', { name: 'Olay' }))
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=25&search=smtp&sort=eventType&dir=asc', expect.anything()))
    await user.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=2&pageSize=25&search=smtp&sort=eventType&dir=asc', expect.anything()))
  })

  it('offers clearing the search when no failure matches', async () => {
    items = []
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />, { path: '/platform/notifications?search=zzz' })
    await screen.findByText('Aramayla eşleşen kayıt yok.')
    await user.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=25', expect.anything()))
  })

  it('keeps the failed delivery page size in the URL from the shared footer', async () => {
    total = 45
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    await user.click(screen.getByRole('combobox', { name: 'Sayfa boyutu' }))
    await user.click(await screen.findByRole('option', { name: '50' }))
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=50', expect.anything()))
  })

  it('has no axe violations', async () => {
    const { container } = renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    expect(await axeViolations(container)).toEqual([])
  })

  it('filters failed deliveries by channel and status through the server query and URL', async () => {
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    await user.click(screen.getAllByRole('button', { name: /^Kanal/ })[0]!)
    await user.click(await screen.findByRole('button', { name: 'Webhook' }))
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=25&channelKind=webhook', expect.anything()))
    await user.click(screen.getAllByRole('button', { name: /^Durum/ })[0]!)
    await user.click(await screen.findByRole('button', { name: 'Sınır aşıldı' }))
    await waitFor(() => expect(apiRequest).toHaveBeenLastCalledWith('platform/notifications/deliveries/failed?page=1&pageSize=25&channelKind=webhook&status=suppressed', expect.anything()))
  })

  it('shows plain final status text and real-route links, and hides retry on suppressed cap overflow', async () => {
    const user = userEvent.setup()
    items = [{ ...delivery, id: 'delivery-2', eventType: 'failed_run_digest', subjectName: '', errorCode: 'hourly_cap', attempts: 0 }]
    renderPlatform(<NotificationAdministration />)
    expect(await screen.findByText('Saatlik bildirim sınırı aşıldığı için bu bildirim gönderilmedi.')).toBeInTheDocument()
    expect(screen.queryByText('hourly_cap')).toBeNull()
    expect(screen.getByText('Başarısız yedek özeti')).toBeInTheDocument()
    expect(screen.queryByRole('link')).toBeNull()
    await user.click(screen.getByRole('button', { name: /İşlemler/ }))
    expect(screen.queryByRole('menuitem', { name: 'Gönderimi yeniden dene' })).toBeNull()
    expect(screen.queryByRole('menuitem', { name: 'Denetim kaydına git' })).toBeNull()
  })

  it('puts real-route links in the row menu and attempts in the details', async () => {
    items = [
      { ...delivery, id: 'delivery-3', tenantId: '', eventType: 'storage_area_capacity', subjectName: 'Alan %90', channelKind: 'webhook', channelName: 'Web kancası', errorCode: 'http_503' },
      { ...delivery, id: 'delivery-4', tenantId: '', eventType: 'certificate_expiry', subjectName: 'Sertifika', channelKind: 'webhook', channelName: 'Web kancası', errorCode: 'http_401' },
    ]
    total = 2
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    await screen.findByText('Alan %90 · Depolama alanı kapasitesi')
    expect(screen.queryByRole('link')).toBeNull()
    await user.click(screen.getAllByRole('button', { name: /İşlemler/ })[0]!)
    expect(await screen.findByRole('menuitem', { name: 'Depolama alanlarına git' })).toHaveAttribute('href', '/platform/storage/areas')
    await user.keyboard('{Escape}')
    await user.click(screen.getAllByRole('button', { name: /İşlemler/ })[1]!)
    expect(await screen.findByRole('menuitem', { name: 'Sertifikalara git' })).toHaveAttribute('href', '/platform?tab=certificates')
    await user.keyboard('{Escape}')
    await user.click(screen.getAllByRole('button', { name: /İşlemler/ })[1]!)
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    const panel = within(await screen.findByRole('dialog'))
    expect(panel.getByText('http_401')).toBeInTheDocument()
    expect(panel.getByText('5')).toBeInTheDocument()
    expect(panel.queryByText('Sonraki deneme')).toBeNull()
    expect(panel.queryByText('Bağlantı')).toBeNull()
    expect(panel.queryByText('Neden')).toBeNull()
  })

  it('labels stopped deletions and links them to the workspace list', async () => {
    items = [{ ...delivery, tenantId: '', eventType: 'deletions_stopped', subjectName: 'Duran silmeler', channelKind: 'webhook', channelName: 'Web kancası', errorCode: 'http_503' }]
    total = 1
    const user = userEvent.setup()
    renderPlatform(<NotificationAdministration />)
    expect(await screen.findByText('Duran silmeler · Duran kopya silmeleri')).toBeInTheDocument()
    await user.click(screen.getAllByRole('button', { name: /İşlemler/ })[0]!)
    expect(await screen.findByRole('menuitem', { name: 'Çalışma alanlarına git' })).toHaveAttribute('href', '/platform/tenants?stoppedDeletions=true')
  })

  it('hides the retry control on a small screen', async () => {
    setViewport(false)
    renderPlatform(<NotificationAdministration />)
    await screen.findByText(/Sunucu A/)
    expect(screen.queryByRole('menuitem', { name: 'Gönderimi yeniden dene' })).toBeNull()
  })
})
