import { formatDateTime } from '@/lib/format'
import { act, screen, waitFor, within } from '@testing-library/react'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { setViewport } from '@/test/viewport'
import { MemoryRouter, useLocation, useNavigate } from 'react-router-dom'
import userEvent from '@testing-library/user-event'
import type { UserEvent } from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/notifications/api'
import type { NotificationChannel, NotificationDelivery, NotificationPolicy } from '@/features/notifications/types'
import { ApiError } from '@/lib/api/client'
import { DeliveriesPage, NotificationsPage } from './notifications-page'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' } }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('@/features/auth/use-auth', () => ({ useAuth: () => ({ user: { userId: 'owner-a' } }) }))
vi.mock('@/features/notifications/api')

const SECRET = 'whsec-very-secret-123'

const policy = (overrides: Partial<NotificationPolicy> = {}): NotificationPolicy => ({
  enabled: false, recoveryNotifications: true, language: 'turkish', updatedAt: null,
  transports: { email: { available: true }, sms: { available: false } }, ...overrides,
})
const channel = (overrides: Partial<NotificationChannel> = {}): NotificationChannel => ({
  id: 'c-mail', kind: 'email', name: 'Ops mailbox', targetDisplay: 'ops@example.com', enabled: true, recipientVerified: true, authentication: 'none', hasSecret: false, secretUpdatedAt: null,
  createdAt: '2026-10-01T08:00:00Z', updatedAt: '2026-10-01T08:00:00Z', lastDelivery: null, ...overrides,
})
const delivery = (overrides: Partial<NotificationDelivery> = {}): NotificationDelivery => ({
  id: 'd1', eventId: 'e1', eventType: 'agent_offline', phase: 'raised', severity: 'critical', subjectKind: 'agent', subjectName: 'build-01', channelKind: 'email',
  channelName: 'Ops mailbox', targetDisplay: 'ops@example.com', status: 'failed', attempts: 4, errorCode: 'smtp_unavailable', nextAttemptAt: '2026-10-14T12:00:00Z', sentAt: null,
  createdAt: '2026-10-14T10:00:00Z', ...overrides,
})

let client: QueryClient
function mount(path = '/') {
  client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const page = path.includes('tab=deliveries') ? <DeliveriesPage /> : <NotificationsPage />
  return render(<MemoryRouter initialEntries={[path]}><QueryClientProvider client={client}>{page}</QueryClientProvider></MemoryRouter>)
}

const openTab = async (_user: UserEvent, name: string) => { await screen.findByRole('heading', { name }) }
const row = async (name: string) => within(await screen.findByRole('row', { name: new RegExp(name) }))
const channelAction = async (user: UserEvent, channelName: string, item: string | RegExp) => {
  await user.click(await screen.findByRole('button', { name: new RegExp(`^İşlemler\\W+${channelName}$`) }))
  await user.click(await screen.findByRole('menuitem', { name: item }))
}
const pickFilter = async (user: UserEvent, filter: string, option: string) => {
  await user.click(screen.getAllByRole('button', { name: new RegExp(`^${filter}`) })[0]!)
  await user.click(await screen.findByRole('button', { name: option }))
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(api.getPolicy).mockResolvedValue(policy())
  vi.mocked(api.getChannels).mockResolvedValue({ items: [channel(), channel({ id: 'c-hook', kind: 'webhook', name: 'Pager', recipientVerified: null, targetDisplay: 'https://hooks.example.com/…', authentication: 'bearer', hasSecret: true })] })
  vi.mocked(api.getDeliveries).mockResolvedValue({ items: [delivery()], totalCount: 1, page: 1, pageSize: 25 })
})

describe('role gating', () => {
  it('shows policy and channels stacked to admins, without nested tabs or deliveries', async () => {
    mount()
    expect(await screen.findByText('Acme · E-posta ve web kancası ile uyarı bildirimleri.')).toBeInTheDocument()
    expect(await screen.findByRole('heading', { name: 'Bildirim politikası' })).toBeInTheDocument()
    await screen.findByLabelText('Bildirimler etkin')
    expect(await screen.findByRole('heading', { name: 'Kanallar' })).toBeInTheDocument()
    expect(screen.queryByRole('tab')).not.toBeInTheDocument()
    expect(api.getDeliveries).not.toHaveBeenCalled()
  })
})

describe('URL state', () => {
  it('shows the deliveries page on its own route', async () => {
    mount('/?tab=deliveries')
    expect(await screen.findByRole('heading', { name: 'Gönderim geçmişi' })).toBeInTheDocument()
    expect(screen.queryByRole('tab')).not.toBeInTheDocument()
  })

  it('falls back to the policy tab for an unknown tab value', async () => {
    mount('/?tab=nope')
    expect(await screen.findByLabelText('Bildirimler etkin')).toBeInTheDocument()
  })

  it('restores delivery filters and page from the URL and drops unknown filter values', async () => {
    vi.mocked(api.getDeliveries).mockResolvedValue({ items: [delivery()], totalCount: 60, page: 2, pageSize: 25 })
    mount('/?tab=deliveries&status=failed&kind=webhook&eventType=bogus&deliveries-page=2')
    await screen.findByText(/build-01/)
    expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 2, pageSize: 25, status: 'failed', kind: 'webhook', eventType: undefined }, expect.anything())
    expect(screen.getAllByRole('button', { name: /^Durum/ })[0]).toHaveTextContent('Başarısız')
  })

  it('clears delivery filters with one action', async () => {
    const user = userEvent.setup()
    mount('/?tab=deliveries&status=failed&kind=webhook')
    await screen.findByText(/build-01/)
    await user.click(screen.getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, status: undefined, kind: undefined, eventType: undefined }, expect.anything()))
  })
})

describe('policy', () => {
  it('sends only the switch that was changed', async () => {
    vi.mocked(api.updatePolicy).mockResolvedValue(policy())
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByLabelText('Bildirimler etkin'))
    await user.click(screen.getByRole('button', { name: 'Politikayı kaydet' }))
    await waitFor(() => expect(vi.mocked(api.updatePolicy).mock.calls[0]?.[1]).toEqual({ enabled: true }))
  })

  it('leaves a switch that was toggled back out of the save', async () => {
    vi.mocked(api.updatePolicy).mockResolvedValue(policy())
    const user = userEvent.setup()
    mount()
    const recovery = await screen.findByLabelText('Düzelme bildirimleri gönder')
    await user.click(recovery)
    await user.click(recovery)
    await user.click(screen.getByRole('button', { name: 'Politikayı kaydet' }))
    await waitFor(() => expect(vi.mocked(api.updatePolicy).mock.calls[0]?.[1]).toEqual({}))
  })

  it('shows the stored values after a save, including a change made elsewhere', async () => {
    vi.mocked(api.updatePolicy).mockResolvedValue(policy({ enabled: true, recoveryNotifications: false }))
    const user = userEvent.setup()
    mount()
    await user.click(await screen.findByLabelText('Bildirimler etkin'))
    await user.click(screen.getByRole('button', { name: 'Politikayı kaydet' }))
    await waitFor(() => expect(screen.getByLabelText('Düzelme bildirimleri gönder')).not.toBeChecked())
    expect(screen.getByLabelText('Bildirimler etkin')).toBeChecked()
  })

  it('lists the notification events on the view-only layout without exposing feature-disabled events', async () => {
    setViewport(false)
    mount()
    const events = await screen.findByText('Olaylar:')
    expect(events.nextElementSibling).toHaveTextContent(/başarısız/i)
    expect(events.nextElementSibling).not.toHaveTextContent(/boyut anomalisi/i)
  })

  it('shows only the enabled and recovery switches', async () => {
    mount()
    await screen.findByLabelText('Bildirimler etkin')
    expect(screen.getByLabelText('Düzelme bildirimleri gönder')).toBeInTheDocument()
    for (const hidden of ['SMS', 'Boyut anomalisi', /güncel değil eşiği/, /Asgari önem/, /Hatırlatma aralığı/]) expect(screen.queryByLabelText(hidden)).not.toBeInTheDocument()
    expect(screen.queryByText('Teknik ayrıntılar')).not.toBeInTheDocument()
  })

  it('changes the alert language from the row and shows the returned value', async () => {
    vi.mocked(api.updatePolicy).mockResolvedValue(policy({ language: 'english' }))
    const user = userEvent.setup()
    mount()
    expect(await screen.findByText('Türkçe')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Değiştir: Bildirim dili' }))
    const dialog = within(await screen.findByRole('dialog'))
    expect(dialog.getByLabelText('Bildirim dili')).toHaveValue('turkish')
    await user.selectOptions(dialog.getByLabelText('Bildirim dili'), 'english')
    await user.click(dialog.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.updatePolicy).toHaveBeenCalledWith('tenant-a', { language: 'english' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(screen.getByText('İngilizce')).toBeInTheDocument()
  })

  it('shows the alert language as view only on small screens', async () => {
    setViewport(false)
    mount()
    expect(await screen.findByText('Bildirim dili:')).toBeInTheDocument()
    expect(screen.getByText('Türkçe')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Değiştir: Bildirim dili' })).not.toBeInTheDocument()
  })
})

describe('channels', () => {
  it('lists channels in a table with status and last delivery, technical details in the side panel', async () => {
    vi.mocked(api.getChannels).mockResolvedValue({ items: [channel({ lastDelivery: { status: 'failed', at: '2026-10-14T10:00:00Z', errorCode: 'smtp_unavailable' } }), channel({ id: 'c-hook', kind: 'webhook', name: 'Pager', recipientVerified: null, targetDisplay: 'https://hooks.example.com/…', authentication: 'bearer', hasSecret: true })] })
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    const mailbox = await row('Ops mailbox')
    const pager = await row('Pager')
    expect(mailbox.getByText('Adres onaylandı')).toBeInTheDocument()
    expect(mailbox.getByText('Etkin')).toBeInTheDocument()
    expect(mailbox.getByText('Başarısız')).toBeInTheDocument()
    expect(mailbox.getByText(/ops@example.com/)).toBeInTheDocument()
    expect(pager.getByText(/https:\/\/hooks.example.com\/…/)).toBeInTheDocument()
    expect(pager.getByText('Henüz gönderim yok')).toBeInTheDocument()
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(pager.queryByText(/Gizli anahtar kayıtlı/)).not.toBeInTheDocument()
    expect(mailbox.queryByText('smtp_unavailable')).not.toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: /^İşlemler\W+Ops mailbox$/ }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    expect(await screen.findByText('smtp_unavailable')).toBeInTheDocument()
    expect(screen.getByText('Kanal kimliği')).toBeInTheDocument()
  })

  it('keeps a channel with no delivery last when sorting by last delivery either way', async () => {
    setViewport(true)
    vi.mocked(api.getChannels).mockResolvedValue({ items: [channel({ id: 'c-none', name: 'Aaa', lastDelivery: null }), channel({ id: 'c-sent', name: 'Bbb', lastDelivery: { status: 'sent', at: '2026-10-14T10:00:00Z', errorCode: null } })] })
    const user = userEvent.setup()
    mount()
    await row('Aaa')
    const header = () => screen.getByRole('button', { name: 'Son gönderim' })
    for (let click = 0; click < 2; click++) {
      await user.click(header())
      expect(header().closest('table')!.querySelectorAll('tbody tr')[1]).toHaveTextContent('Aaa')
    }
  })

  it('offers the secret action only for a webhook that holds a secret', async () => {
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await user.click(await screen.findByRole('button', { name: /^İşlemler\W+Ops mailbox$/ }))
    expect((await screen.findAllByRole('menuitem')).map(item => item.textContent)).toEqual(['Düzenle', 'Test gönder', 'Devre dışı bırak', 'Sil', 'Teknik ayrıntılar'])
    await user.keyboard('{Escape}')
    await user.click(await screen.findByRole('button', { name: /^İşlemler\W+Pager$/ }))
    expect(await screen.findByRole('menuitem', { name: /(?:Secret|Gizli anahtarı) temizle/ })).toBeInTheDocument()
  })

  it('shows an empty state with the add action when there is no channel', async () => {
    vi.mocked(api.getChannels).mockResolvedValue({ items: [] })
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    expect(await screen.findByText('Henüz bildirim kanalı yok.')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Kanal ekle' })).toBeInTheDocument()
  })

  it('shows an error with a retry when the channels cannot be loaded', async () => {
    vi.mocked(api.getChannels).mockRejectedValueOnce(new ApiError(503, { error: 'service_unavailable' })).mockResolvedValue({ items: [channel()] })
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await user.click(await screen.findByRole('button', { name: /tekrar|dene|yenile/i }))
    expect(await row('Ops mailbox')).toBeTruthy()
  })

  it('hides every mutating action on small screens', async () => {
    setViewport(false)
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    expect(await screen.findByRole('list', { name: 'Kanallar' })).toBeInTheDocument()
    expect(screen.getByText('Ops mailbox')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Kanal ekle' })).not.toBeInTheDocument()
  })

  it('shows confirmation state and resends the confirmation instead of a test for an unconfirmed address', async () => {
    vi.mocked(api.getChannels).mockResolvedValue({ items: [channel({ recipientVerified: false })] })
    vi.mocked(api.testChannel).mockResolvedValue({ deliveryId: 'd9' })
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    expect((await row('Ops mailbox')).getByText('Adres onayı bekleniyor')).toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: /^İşlemler\W+Ops mailbox$/ }))
    expect(screen.queryByRole('menuitem', { name: 'Test gönder' })).not.toBeInTheDocument()
    await user.click(await screen.findByRole('menuitem', { name: 'Onay isteğini yeniden gönder' }))
    expect(await screen.findByRole('status')).toHaveTextContent('Onay isteği')
    expect(api.testChannel).toHaveBeenCalledWith('tenant-a', 'c-mail')
  })

  it('shows a friendly error for a rate-limited test', async () => {
    vi.mocked(api.testChannel).mockRejectedValue(new ApiError(409, { error: 'notification_test_rate_limited' }))
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await channelAction(user, 'Ops mailbox', 'Test gönder')
    expect(await screen.findByRole('alert')).toHaveTextContent('saatlik test sınırına')
  })

  it('shows a friendly error when the transport is not configured and a success note otherwise', async () => {
    vi.mocked(api.testChannel).mockRejectedValueOnce(new ApiError(409, { error: 'transport_not_configured' })).mockResolvedValueOnce({ deliveryId: 'd9' })
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await channelAction(user, 'Ops mailbox', 'Test gönder')
    expect(await screen.findByRole('alert')).toHaveTextContent('platform aktarımı yapılandırılmamış')
    await channelAction(user, 'Ops mailbox', 'Test gönder')
    expect(await screen.findByRole('status')).toHaveTextContent('kuyruğa alındı')
    expect(api.testChannel).toHaveBeenLastCalledWith('tenant-a', 'c-mail')
  })

  it('takes a new webhook secret once and retains it nowhere', async () => {
    vi.mocked(api.createChannel).mockResolvedValue(channel({ id: 'c-new', kind: 'webhook', name: 'Yeni', authentication: 'hmac', hasSecret: true }))
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await user.click(await screen.findByRole('button', { name: 'Kanal ekle' }))
    const dialog = within(await screen.findByRole('dialog'))
    expect(dialog.getByText(/onay e-postası gönderilir/)).toBeInTheDocument()
    expect(dialog.getByText(/Olay ve önem bilgileri/)).toBeInTheDocument()
    await user.selectOptions(dialog.getByLabelText('Tür'), 'webhook')
    expect(dialog.getByText(/JSON/)).toBeInTheDocument()
    await user.type(dialog.getByLabelText('Ad'), 'Yeni')
    await user.type(dialog.getByLabelText("Web kancası adresi"), 'https://hooks.example.com/abc')
    const input = dialog.getByLabelText('Gizli anahtar')
    expect(input).toHaveAttribute('type', 'password')
    await user.type(input, SECRET)
    await user.click(dialog.getByRole('button', { name: 'Kanal ekle' }))
    await waitFor(() => expect(api.createChannel).toHaveBeenCalledWith('tenant-a', { kind: 'webhook', name: 'Yeni', target: 'https://hooks.example.com/abc', authentication: 'hmac', secret: SECRET }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(document.body.innerHTML).not.toContain(SECRET)
    expect(JSON.stringify(client.getQueryCache().getAll().map((query) => query.queryKey))).not.toContain(SECRET)
    expect(JSON.stringify(client.getQueryCache().getAll().map((query) => query.state.data))).not.toContain(SECRET)
  })

  it('sets a webhook secret from the edit dialog through a password input cleared on submit', async () => {
    vi.mocked(api.updateChannel).mockResolvedValue(channel({ id: 'c-hook', kind: 'webhook', name: 'Pager', authentication: 'bearer', hasSecret: true }))
    vi.mocked(api.setChannelSecret).mockResolvedValue(channel({ id: 'c-hook', kind: 'webhook', name: 'Pager', authentication: 'bearer', hasSecret: true }))
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await channelAction(user, 'Pager', 'Düzenle')
    const dialog = within(await screen.findByRole('dialog'))
    expect(dialog.queryByLabelText('Kimlik doğrulama')).not.toBeInTheDocument()
    const input = dialog.getByLabelText('Gizli anahtar') as HTMLInputElement
    expect(input.type).toBe('password')
    await user.type(input, SECRET)
    await user.click(dialog.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.setChannelSecret).toHaveBeenCalledWith('tenant-a', 'c-hook', SECRET))
    expect(document.body.innerHTML).not.toContain(SECRET)
  })

  it('does not retain a new channel secret after a failed creation', async () => {
    vi.mocked(api.createChannel).mockRejectedValue(new ApiError(503, { error: 'service_unavailable' }))
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await user.click(await screen.findByRole('button', { name: 'Kanal ekle' }))
    const dialog = within(await screen.findByRole('dialog'))
    await user.selectOptions(dialog.getByLabelText('Tür'), 'webhook')
    await user.type(dialog.getByLabelText('Ad'), 'Yeni')
    await user.type(dialog.getByLabelText('Web kancası adresi'), 'https://hooks.example.com/abc')
    const input = dialog.getByLabelText('Gizli anahtar')
    await user.type(input, SECRET)
    await user.click(dialog.getByRole('button', { name: 'Kanal ekle' }))
    expect(await dialog.findByRole('alert')).toBeInTheDocument()
    expect(input).toHaveValue('')
    expect(document.body.innerHTML).not.toContain(SECRET)
    await waitFor(() => expect(JSON.stringify(client.getMutationCache().getAll().map(mutation => mutation.state.variables))).not.toContain(SECRET))
  })

  it('clears a secret after confirmation and deletes a channel', async () => {
    vi.mocked(api.clearChannelSecret).mockResolvedValue(channel({ id: 'c-hook' }))
    vi.mocked(api.deleteChannel).mockResolvedValue(undefined)
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await channelAction(user, 'Pager', /(?:Secret|Gizli anahtarı) temizle/)
    const clearDialog = await screen.findByRole('alertdialog', { name: /gizli anahtar/i })
    await user.click(within(clearDialog).getByRole('button', { name: "Gizli anahtarı temizle" }))
    await waitFor(() => expect(api.clearChannelSecret).toHaveBeenCalledWith('tenant-a', 'c-hook'))
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
    await channelAction(user, 'Ops mailbox', 'Sil')
    const deletion = within(await screen.findByRole('alertdialog'))
    const confirm = deletion.getByRole('button', { name: 'Kanalı sil' })
    expect(confirm).toBeDisabled()
    expect(deletion.getByText(/Gönderim geçmişi korunur/)).toBeInTheDocument()
    await user.type(deletion.getByRole('textbox'), 'ops mailbox')
    expect(confirm).toBeDisabled()
    expect(api.deleteChannel).not.toHaveBeenCalled()
    await user.clear(deletion.getByRole('textbox'))
    await user.type(deletion.getByRole('textbox'), 'Ops mailbox')
    await user.click(confirm)
    await waitFor(() => expect(api.deleteChannel).toHaveBeenCalledWith('tenant-a', 'c-mail'))
  })

  it('toggles enablement', async () => {
    vi.mocked(api.setChannelEnabled).mockResolvedValue(channel({ enabled: false }))
    const user = userEvent.setup()
    mount()
    await openTab(user, 'Kanallar')
    await channelAction(user, 'Ops mailbox', 'Devre dışı bırak')
    await waitFor(() => expect(api.setChannelEnabled).toHaveBeenCalledWith('tenant-a', 'c-mail', false))
  })
})

describe('delivery history', () => {
  it('clears all delivery filters from the empty state', async () => {
    vi.mocked(api.getDeliveries).mockResolvedValue({ items: [], totalCount: 0, page: 1, pageSize: 25 })
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    await pickFilter(user, 'Durum', 'Başarısız')
    await pickFilter(user, 'Kanal türü', 'Webhook')
    await pickFilter(user, 'Olay türü', 'Test bildirimi')
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ status: 'failed', kind: 'webhook', eventType: 'test' }), expect.anything()))
    const empty = screen.getByText('Aramayla eşleşen kayıt yok.').parentElement!
    await user.click(within(empty).getByRole('button', { name: 'Filtreleri temizle' }))
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, status: undefined, kind: undefined, eventType: undefined }, expect.anything()))
  })

  it('lists deliveries in a table with status badge, attempts and error code, with technical ids in the details panel', async () => {
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    const delivery = await row('build-01')
    expect(delivery.getByText('Başarısız')).toBeInTheDocument()
    expect(delivery.getByText('Ops mailbox')).toBeInTheDocument()
    expect(delivery.getByText('4')).toBeInTheDocument()
    expect(delivery.getByText('smtp_unavailable')).toBeInTheDocument()
    expect(delivery.queryByText('e1')).toBeNull()
    expect(delivery.getByTitle(formatDateTime('2026-10-14T10:00:00Z'))).toBeVisible()
    await user.click(delivery.getByRole('button', { name: /İşlemler/ }))
    await user.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
    expect(within(await screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })).getByText('e1')).toBeVisible()
  })

  it('shows an empty state with a refresh action when there are no deliveries', async () => {
    vi.mocked(api.getDeliveries).mockResolvedValue({ items: [], totalCount: 0, page: 1, pageSize: 25 })
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    expect(await screen.findByText('Gönderim kaydı bulunamadı.')).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Yenile' }))
    await waitFor(() => expect(api.getDeliveries).toHaveBeenCalledTimes(2))
  })

  it('shows an error with a retry when the deliveries cannot be loaded', async () => {
    vi.mocked(api.getDeliveries).mockRejectedValueOnce(new ApiError(503, { error: 'service_unavailable' })).mockResolvedValue({ items: [delivery()], totalCount: 1, page: 1, pageSize: 25 })
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    await user.click(await screen.findByRole('button', { name: /tekrar|dene|yenile/i }))
    expect(await row('build-01')).toBeTruthy()
  })

  it('shows deliveries as cards on small screens, view only', async () => {
    setViewport(false)
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    expect(await screen.findByRole('list', { name: 'Gönderim geçmişi' })).toBeInTheDocument()
    expect(screen.getByText(/build-01/)).toBeInTheDocument()
    expect(screen.getByText('Başarısız')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /İşlemler/ })).not.toBeInTheDocument()
  })

  it('sends status, kind and eventType filters and resets to page 1', async () => {
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    await screen.findByText(/build-01/)
    expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, status: undefined, kind: undefined, eventType: undefined }, expect.anything())
    await pickFilter(user, 'Durum', 'Başarısız')
    await pickFilter(user, 'Kanal türü', 'Webhook')
    await pickFilter(user, 'Olay türü', 'Test bildirimi')
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, status: 'failed', kind: 'webhook', eventType: 'test' }, expect.anything()))
  })

  it('sends search and sorting together with the filters, back on page 1', async () => {
    vi.mocked(api.getDeliveries).mockResolvedValue({ items: [delivery()], totalCount: 60, page: 2, pageSize: 25 })
    const user = userEvent.setup()
    mount('/?tab=deliveries&status=failed&deliveries-page=2')
    await screen.findByText(/build-01/)
    expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 2, pageSize: 25, status: 'failed' }, expect.anything())
    await user.type(screen.getByRole('searchbox', { name: 'Gönderim ara' }), 'smtp')
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, status: 'failed', search: 'smtp' }, expect.anything()))
    await user.click(screen.getByRole('button', { name: /Deneme/ }))
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 1, pageSize: 25, status: 'failed', search: 'smtp', sort: 'attempts', dir: 'desc' }, expect.anything()))
  })

  it('keeps page 2 while its answer is loading after a filter change', async () => {
    const second = Promise.withResolvers<{ items: NotificationDelivery[]; totalCount: number; page: number; pageSize: number }>()
    vi.mocked(api.getDeliveries)
      .mockResolvedValueOnce({ items: [delivery()], totalCount: 1, page: 1, pageSize: 25 })
      .mockImplementationOnce(() => second.promise)
    const user = userEvent.setup()
    const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    function Nav() {
      const navigate = useNavigate()
      const location = useLocation()
      return <><output data-testid="loc">{location.search}</output><button type="button" onClick={() => navigate('/?tab=deliveries&deliveries-page=2')}>ikinci sayfa</button></>
    }
    render(<MemoryRouter initialEntries={['/?tab=deliveries']}><QueryClientProvider client={client}><DeliveriesPage /><Nav /></QueryClientProvider></MemoryRouter>)
    await screen.findByText(/build-01/)
    await user.click(screen.getByRole('button', { name: 'ikinci sayfa' }))
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', { page: 2, pageSize: 25, status: undefined, kind: undefined, eventType: undefined }, expect.anything()))
    expect(screen.getByTestId('loc')).toHaveTextContent('deliveries-page=2')
    await act(async () => second.resolve({ items: [delivery()], totalCount: 60, page: 2, pageSize: 25 }))
    expect(screen.getByTestId('loc')).toHaveTextContent('deliveries-page=2')
  })

  it('pages through results', async () => {
    vi.mocked(api.getDeliveries).mockResolvedValue({ items: [delivery()], totalCount: 60, page: 1, pageSize: 25 })
    const user = userEvent.setup()
    mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    await screen.findByText(/build-01/)
    await user.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(api.getDeliveries).toHaveBeenLastCalledWith('tenant-a', expect.objectContaining({ page: 2 }), expect.anything()))
  })
})

describe('accessibility', () => {
  it('has no axe violations on the workspace notifications and deliveries pages', async () => {
    const user = userEvent.setup()
    const first = mount()
    await screen.findByLabelText('Bildirimler etkin')
    expect(await axeViolations(first.container)).toEqual([])
    await openTab(user, 'Kanallar')
    await row('Ops mailbox')
    expect(await axeViolations(first.container)).toEqual([])
    first.unmount()
    const second = mount('/?tab=deliveries')
    await openTab(user, 'Gönderim geçmişi')
    await row('build-01')
    expect(await axeViolations(second.container)).toEqual([])
  })
})
