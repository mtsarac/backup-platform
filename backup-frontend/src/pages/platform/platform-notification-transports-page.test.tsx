import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from '@/features/platform/notifications/api'
import type { EmailTransport, NotificationTransports, SmsTransport, WebhookTransport } from '@/features/platform/notifications/types'
import { renderPlatform } from '@/features/platform/test-utils'
import { PlatformNotificationTransportsPage } from './platform-notification-transports-page'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import { tx } from '@/lib/i18n'
import { setViewportWidth } from '@/test/viewport'
import { axeViolations } from '@/test/axe'
import { ApiError } from '@/lib/api/client'
import { actionName } from '@/lib/accessible-name'

const retention = vi.hoisted(() => vi.fn())
vi.mock('@/features/platform/notifications/api')
vi.mock('@/features/platform/notifications/administration', () => ({
  RetentionForm: () => null,
}))
vi.mock('@/features/platform/notifications/hooks', async (original) => ({ ...await original<object>(), useNotificationHistoryRetention: retention }))

const SECRET = 'smtp-pass-123'
const email = (overrides: Partial<EmailTransport> = {}): EmailTransport => ({
  enabled: false, configured: false, host: null, port: null, security: 'starttls', username: null, fromAddress: null, fromName: null, hasSecret: false, secretUpdatedAt: null, updatedAt: null, ...overrides,
})
const sms: SmsTransport = { enabled: false, configured: false, provider: 'generic-http', endpoint: null, authentication: 'none', username: null, headerName: null, sender: null, hasSecret: false, secretUpdatedAt: null, updatedAt: null }
const webhook = (overrides: Partial<WebhookTransport> = {}): WebhookTransport => ({
  enabled: false, configured: false, endpoint: null, authentication: 'none', hasSecret: false, secretUpdatedAt: null, updatedAt: null, ...overrides,
})
const serve = (value: EmailTransport, hook?: WebhookTransport) => vi.mocked(api.getTransports).mockResolvedValue({ email: value, sms, webhook: hook } satisfies NotificationTransports)

beforeEach(() => { vi.resetAllMocks(); serve(email()); retention.mockReturnValue({ data: { retentionDays: 90 }, isPending: false, error: null }) })

const opener = (title = 'E-posta (SMTP)') => new RegExp(`^(Değiştir|Kur) - ${title.replace(/[()]/g, '\\$&')}$`)
const open = async (title?: string) => userEvent.click(await screen.findByRole('button', { name: opener(title) }))

describe('platform notification transports page', () => {
  it('shows no SMS gateway while the SMS feature is off', async () => {
    setFeatureFlags({})
    renderPlatform(<PlatformNotificationTransportsPage />)
    await screen.findByText(tx('E-posta (SMTP)'))
    expect(screen.queryByText(tx('SMS ağ geçidi'))).not.toBeInTheDocument()
  })

  it.each([
    ['enabled and complete', { enabled: true, configured: true, host: 'smtp.example.com', port: 465 }, 'Çalışıyor'],
    ['complete but switched off', { enabled: false, configured: true, host: 'smtp.example.com', port: 465 }, 'Kapalı'],
    ['switched on with settings missing', { enabled: true, configured: false }, 'Ayarlar eksik'],
    ['never set up', {}, 'Kurulmadı'],
  ])('tells at a glance whether email delivery works when it is %s', async (_state, transport, verdict) => {
    serve(email(transport))
    renderPlatform(<PlatformNotificationTransportsPage />)
    expect(await screen.findByText(verdict)).toBeVisible()
  })

  it('keeps host, port and secret dates under collapsed copyable technical details and still says SMS is unverified', async () => {
    setFeatureFlags({ sms: true })
    serve(email({ enabled: true, configured: true, host: 'smtp.example.com', port: 465, security: 'implicit', fromAddress: 'noreply@example.com', hasSecret: true, secretUpdatedAt: '2026-10-14T10:00:00Z' }))
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    expect(screen.queryByText(tx('SMS ağ geçidi'))).not.toBeInTheDocument()
    const card = within(await screen.findByRole('region', { name: tx('E-posta (SMTP)') }))
    expect(await card.findByDisplayValue('noreply@example.com')).toBeVisible()
    expect(card.queryByDisplayValue('smtp.example.com')).not.toBeInTheDocument()
    expect(card.queryByDisplayValue('465')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Gizli değerin ayarlandığı zaman/ })).not.toBeInTheDocument()
    await user.click(card.getByRole('button', { name: 'Teknik ayrıntılar' }))
    const dialog = within(card.getByRole('region', { name: 'Teknik ayrıntılar' }))
    expect(dialog.getByDisplayValue('smtp.example.com')).toBeVisible()
    expect(dialog.getByDisplayValue('465')).toBeVisible()
    expect(dialog.queryByRole('button', { name: /Kayıtlı sunucu/ })).not.toBeInTheDocument()
    expect(dialog.getByText(/Gizli değerin ayarlandığı zaman/)).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await open('SMS ağ geçidi')
    expect(screen.getByText('UYGULANDI - DOĞRULANMADI')).toBeInTheDocument()
    expect(screen.getByText(/genel bir HTTP JSON bağdaştırıcısı/)).toBeInTheDocument()
  })

  it('validates the port and saves the email transport', async () => {
    vi.mocked(api.updateEmailTransport).mockResolvedValue(email())
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    await user.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    await screen.findByRole('region', { name: 'Teknik ayrıntılar' })
    await user.type(await screen.findByLabelText('Sunucu'), 'smtp.example.com')
    await user.clear(screen.getByLabelText("Bağlantı noktası"))
    await user.type(screen.getByLabelText("Bağlantı noktası"), '70000')
    await user.type(screen.getByLabelText('Gönderen adresi'), 'noreply@example.com')
    expect(within(screen.getByRole('region', { name: tx('E-posta (SMTP)') })).getByRole('button', { name: 'Kaydet' })).toBeDisabled()
    await user.clear(screen.getByLabelText("Bağlantı noktası"))
    await user.type(screen.getByLabelText("Bağlantı noktası"), '587')
    await user.click(within(screen.getByRole('region', { name: tx('E-posta (SMTP)') })).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.updateEmailTransport).toHaveBeenCalledWith({ enabled: false, host: 'smtp.example.com', port: 587, security: 'starttls', username: null, fromAddress: 'noreply@example.com', fromName: null }))
  })

  it('sends the SMTP password once from a password input and never renders it', async () => {
    vi.mocked(api.setEmailSecret).mockResolvedValue(email({ hasSecret: true, secretUpdatedAt: '2026-10-14T10:00:00Z' }))
    const user = userEvent.setup()
    const { client } = renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    const input = await screen.findByLabelText('Yeni SMTP parolası') as HTMLInputElement
    expect(input.type).toBe('password')
    await user.type(input, SECRET)
    await user.click(screen.getAllByRole('button', { name: 'Ayarla' })[0]!)
    await waitFor(() => expect(api.setEmailSecret).toHaveBeenCalledWith(SECRET))
    await waitFor(() => expect(input.value).toBe(''))
    expect(document.body.innerHTML).not.toContain(SECRET)
    expect(JSON.stringify(client.getQueryCache().getAll().map((query) => [query.queryKey, query.state.data]))).not.toContain(SECRET)
  })
  it.each([
    ['e-mail', 'E-posta (SMTP)', 'Yeni SMTP parolası', 'setEmailSecret', 'clearEmailSecret', 'updateEmailTransport'],
    ['SMS', 'SMS ağ geçidi', 'Yeni Taşıyıcı kayıt anahtarı', 'setSmsSecret', 'clearSmsSecret', 'updateSmsTransport'],
    ['webhook', 'Webhook', 'Yeni Webhook gizli değeri', 'setWebhookSecret', 'clearWebhookSecret', 'updateWebhookTransport'],
  ] as const)('saves %s settings right after setting or clearing its secret without a reload', async (_label, title, secretLabel, setSecretKey, clearSecretKey, updateKey) => {
    setFeatureFlags({ sms: true })
    const first = email({ version: '10', host: 'smtp.example.com', port: 587, security: 'starttls', fromAddress: 'noreply@example.com', configured: true })
    const afterSet = { ...first, version: '11', hasSecret: true }
    const afterClear = { ...first, version: '12', hasSecret: false }
    const smsWithSecret: SmsTransport = { ...sms, version: '11', authentication: 'bearer', endpoint: 'https://sms.example.com/send', hasSecret: true }
    const initialTransports: NotificationTransports = {
      email: first,
      sms: { ...smsWithSecret, version: '10', hasSecret: false },
      webhook: webhook({ version: '10', authentication: 'hmac' }),
    }
    let current = initialTransports
    vi.mocked(api.getTransports).mockImplementation(async () => current)
    vi.mocked(api[setSecretKey]).mockImplementation(async () => {
      current = { ...initialTransports,
        email: updateKey === 'updateEmailTransport' ? afterSet : initialTransports.email,
        sms: updateKey === 'updateSmsTransport' ? smsWithSecret : initialTransports.sms,
        webhook: updateKey === 'updateWebhookTransport' ? webhook({ version: '11', authentication: 'hmac', hasSecret: true }) : initialTransports.webhook }
      return afterSet as never
    })
    vi.mocked(api[clearSecretKey]).mockImplementation(async () => {
      current = initialTransports
      return afterClear as never
    })
    vi.mocked(api[updateKey]).mockImplementation(async (input) => {
      if (input.version !== '11' && input.version !== '12') throw new ApiError(409, { error: 'setting_changed' })
      return (updateKey === 'updateSmsTransport' ? smsWithSecret : updateKey === 'updateWebhookTransport' ? webhook({ version: '12', authentication: 'hmac', hasSecret: false }) : afterClear) as never
    })
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open(title)
    const card = within(await screen.findByRole('region', { name: title }))

    await user.type(await card.findByLabelText(secretLabel), SECRET)
    await user.click(card.getByRole('button', { name: 'Ayarla' }))
    await waitFor(() => expect(api[setSecretKey]).toHaveBeenCalledWith(SECRET))
    await user.click(card.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api[updateKey]).toHaveBeenCalled())
    expect(vi.mocked(api[updateKey]).mock.calls[0]![0].version).toBe('11')
    expect(card.queryByText('Bu ayar siz düzenlerken başkası tarafından değiştirildi.')).not.toBeInTheDocument()
    await waitFor(() => expect(card.getByRole('button', { name: 'Kaydet' })).toBeEnabled())

    await user.click(card.getByRole('button', { name: 'Temizle' }))
    const dialog = await screen.findByRole('alertdialog')
    await user.click(within(dialog).getByRole('button', { name: 'Gizli değeri temizle' }))
    await waitFor(() => expect(api[clearSecretKey]).toHaveBeenCalled())
    expect(card.getByRole('button', { name: 'Kaydet' })).toBeEnabled()
    await user.click(card.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api[updateKey]).toHaveBeenCalledTimes(2))
    expect(vi.mocked(api[updateKey]).mock.calls[1]![0].version).toBe('12')
    expect(card.queryByText('Bu ayar siz düzenlerken başkası tarafından değiştirildi.')).not.toBeInTheDocument()
  })

  it('clears the stored secret', async () => {
    serve(email({ hasSecret: true, secretUpdatedAt: '2026-10-14T10:00:00Z' }))
    vi.mocked(api.clearEmailSecret).mockResolvedValue(email())
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    expect(await screen.findByText(tx('{0}: kayıtlı. Kayıtlı değer geri okunamaz.', { '0': tx('SMTP parolası') }))).toBeVisible()
    expect(screen.queryByText(tx('Kayıtlı'), { exact: true })).not.toBeInTheDocument()
    await user.click(await screen.findByRole('button', { name: 'Temizle' }))
    expect(api.clearEmailSecret).not.toHaveBeenCalled()
    const dialog = await screen.findByRole('alertdialog')
    for (const part of ['Ne olacak?', 'Kimleri etkiler?', 'Geri alınabilir mi?']) expect(dialog).toHaveTextContent(part)
    serve(email())
    await user.click(screen.getByRole('button', { name: "Gizli değeri temizle" }))
    await waitFor(() => expect(api.clearEmailSecret).toHaveBeenCalled())
    expect(await screen.findByText(tx('{0}: ayarlanmadı.', { '0': tx('SMTP parolası') }))).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Temizle' })).not.toBeInTheDocument()
  })

  it.each([
    ['never set up', {}, 'Kur'],
    ['set up but incomplete', { enabled: true }, 'Değiştir'],
  ])('names the button of a channel that is %s', async (_state, transport, label) => {
    serve(email(transport))
    renderPlatform(<PlatformNotificationTransportsPage />)
    expect(await screen.findByRole('button', { name: actionName(label, 'E-posta (SMTP)') })).toBeVisible()
  })

  it('asks before leaving a changed form and never sends another row', async () => {
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    await user.type(screen.getByLabelText('Gönderen adresi'), 'noreply@example.com')
    await user.click(screen.getByRole('button', { name: 'Vazgeç' }))
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Değişiklikleri at' }))
    await open()
    expect(screen.getByLabelText('Gönderen adresi')).toHaveValue('')
    expect(api.updateEmailTransport).not.toHaveBeenCalled()
    expect(api.updateSmsTransport).not.toHaveBeenCalled()
  })

  it('shows saved email settings after a reload', async () => {
    const saved = email({ host: 'smtp.saved.example.com', port: 2525, fromAddress: 'saved@example.com' })
    vi.mocked(api.updateEmailTransport).mockResolvedValue(saved)
    serve(email())
    const user = userEvent.setup()
    const { unmount } = renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    await user.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    await user.type(await screen.findByLabelText('Sunucu'), 'smtp.saved.example.com')
    await user.type(screen.getByLabelText('Gönderen adresi'), 'saved@example.com')
    await user.click(within(screen.getByRole('region', { name: tx('E-posta (SMTP)') })).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.updateEmailTransport).toHaveBeenCalled())
    serve(saved)
    unmount()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    await user.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(await screen.findByDisplayValue('smtp.saved.example.com')).toBeVisible()
    expect(screen.getByDisplayValue('saved@example.com')).toBeVisible()
  })

  it('shows saved SMS settings after a reload', async () => {
    setFeatureFlags({ sms: true })
    const saved = { ...sms, endpoint: 'https://sms.saved.example.com', sender: 'SAVED' }
    vi.mocked(api.getTransports).mockResolvedValue({ email: email(), sms })
    vi.mocked(api.updateSmsTransport).mockResolvedValue(saved)
    const user = userEvent.setup()
    const { unmount } = renderPlatform(<PlatformNotificationTransportsPage />)
    await open('SMS ağ geçidi')
    await user.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    await user.type(await screen.findByLabelText('Uç nokta (https://…)'), 'https://sms.saved.example.com')
    await user.click(within(screen.getByRole('region', { name: tx('SMS ağ geçidi') })).getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(api.updateSmsTransport).toHaveBeenCalled())
    vi.mocked(api.getTransports).mockResolvedValue({ email: email(), sms: saved })
    unmount()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open('SMS ağ geçidi')
    await user.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    expect(await screen.findByDisplayValue('https://sms.saved.example.com')).toBeVisible()
    setFeatureFlags({})
  })
  it('keeps the transports when only the retention period cannot be loaded', async () => {
    retention.mockReturnValue({ data: undefined, isPending: false, error: new Error('down') })
    renderPlatform(<PlatformNotificationTransportsPage />)
    expect(await screen.findByText(tx('E-posta (SMTP)'))).toBeVisible()
    expect(screen.getByRole('button', { name: 'Yeniden dene' })).toBeVisible()
  })

  it('keeps the retention row with one error when the transports cannot be loaded', async () => {
    vi.mocked(api.getTransports).mockRejectedValue(new Error('down'))
    renderPlatform(<PlatformNotificationTransportsPage />)
    expect(await screen.findByRole('button', { name: actionName('Değiştir', 'Bildirim geçmişi saklama süresi') })).toBeVisible()
    expect(screen.getAllByRole('button', { name: 'Yeniden dene' })).toHaveLength(1)
  })

  it('closes without a question after saving values typed with spaces around them', async () => {
    const saved = email({ host: 'smtp.example.com', port: 587, fromAddress: 'noreply@example.com' })
    vi.mocked(api.updateEmailTransport).mockImplementation(async () => { serve(saved); return saved })
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open()
    await user.click(screen.getByRole('button', { name: 'Teknik ayrıntılar' }))
    await user.type(await screen.findByLabelText('Sunucu'), ' smtp.example.com ')
    await user.type(screen.getByLabelText('Gönderen adresi'), ' noreply@example.com ')
    await user.type(screen.getByLabelText('Gönderen adı'), '  ')
    await user.click(screen.getByRole('button', { name: 'Kaydet' }))
    await waitFor(() => expect(screen.getByLabelText('Sunucu')).toHaveValue('smtp.example.com'))
    await user.click(screen.getByRole('button', { name: 'Vazgeç' }))
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(await screen.findByRole('button', { name: opener() })).toBeVisible()
  })

  it.each([1023, 1024])('offers the transport forms only from 1024 px (%i)', async (width) => {
    setViewportWidth(width)
    renderPlatform(<PlatformNotificationTransportsPage />)
    const notice = 'Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.'
    if (width >= 1024) {
      expect(await screen.findByRole('button', { name: opener() })).toBeVisible()
      expect(screen.queryByText(notice)).not.toBeInTheDocument()
    } else {
      expect(await screen.findByText(notice)).toBeVisible()
      expect(screen.queryByRole('button', { name: /Değiştir|Kur/ })).not.toBeInTheDocument()
    }
    expect(api.updateEmailTransport).not.toHaveBeenCalled()
    expect(await axeViolations(document.body)).toEqual([])
    setViewportWidth(1440)
  })

  it('configures the webhook destination, authentication and enabled state', async () => {
    vi.mocked(api.updateWebhookTransport).mockResolvedValue(webhook())
    serve(email(), webhook())
    const user = userEvent.setup()
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open(tx('Webhook'))
    const card = within(await screen.findByRole('region', { name: tx('Webhook') }))
    await user.click(card.getByRole('checkbox', { name: tx('Webhook aktarımı etkin') }))
    await user.type(card.getByLabelText(tx('Uç nokta (https://…)')), 'https://hooks.example.com/alerts')
    await user.selectOptions(card.getByLabelText(tx('Kimlik doğrulama')), 'bearer')
    await user.click(card.getByRole('button', { name: tx('Kaydet') }))
    await waitFor(() => expect(api.updateWebhookTransport).toHaveBeenCalledWith({ enabled: true, endpoint: 'https://hooks.example.com/alerts', authentication: 'bearer' }))
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('attaches and detaches the webhook secret without ever showing it', async () => {
    vi.mocked(api.setWebhookSecret).mockResolvedValue(webhook({ hasSecret: true }))
    vi.mocked(api.clearWebhookSecret).mockResolvedValue(webhook({ hasSecret: false }))
    const user = userEvent.setup()
    serve(email(), webhook({ configured: true, enabled: true, endpoint: 'https://hooks.example.com/alerts', authentication: 'hmac', hasSecret: true }))
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open(tx('Webhook'))
    const card = within(await screen.findByRole('region', { name: tx('Webhook') }))
    expect(card.getByText(/Webhook gizli değeri: kayıtlı/)).toBeVisible()
    expect(card.getByLabelText(tx('Yeni Webhook gizli değeri'))).toHaveValue('')
    await user.type(card.getByLabelText(tx('Yeni Webhook gizli değeri')), 'whsec-super-secret-123')
    expect(document.body.textContent).not.toContain('whsec-super-secret-123')
    await user.click(card.getByRole('button', { name: tx('Ayarla') }))
    await waitFor(() => expect(api.setWebhookSecret).toHaveBeenCalledWith('whsec-super-secret-123'))
    expect(card.getByLabelText(tx('Yeni Webhook gizli değeri'))).toHaveValue('')
    await user.click(card.getByRole('button', { name: tx('Temizle') }))
    await user.click(await screen.findByRole('button', { name: tx('Gizli değeri temizle') }))
    await waitFor(() => expect(api.clearWebhookSecret).toHaveBeenCalledOnce())
    expect(document.body.textContent).not.toContain('whsec-super-secret-123')
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('shows the queued test notice with the saved redacted destination and time', async () => {
    vi.mocked(api.testWebhookTransport).mockResolvedValue({ deliveryId: 'delivery-1' })
    const user = userEvent.setup()
    serve(email(), webhook({ configured: true, enabled: true, endpoint: 'https://hooks.example.com/alerts/secret-path', authentication: 'hmac', hasSecret: true }))
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open(tx('Webhook'))
    const card = within(await screen.findByRole('region', { name: tx('Webhook') }))
    await user.click(card.getByRole('button', { name: tx('Deneme gönder') }))
    expect(await screen.findByText(tx('Deneme sıraya alındı'))).toBeVisible()
    expect(card.getByText(/https:\/\/hooks\.example\.com\/…/)).toBeVisible()
    expect(card.queryByText(/secret-path/)).not.toBeInTheDocument()
    expect(api.testWebhookTransport).toHaveBeenCalledOnce()
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('disables the test button while the form has unsaved changes', async () => {
    vi.mocked(api.testWebhookTransport).mockResolvedValue({ deliveryId: 'delivery-1' })
    const user = userEvent.setup()
    serve(email(), webhook({ configured: true, enabled: true, endpoint: 'https://hooks.example.com/alerts', authentication: 'bearer', hasSecret: true }))
    renderPlatform(<PlatformNotificationTransportsPage />)
    await open(tx('Webhook'))
    const card = within(await screen.findByRole('region', { name: tx('Webhook') }))
    await user.type(card.getByLabelText(tx('Uç nokta (https://…)')), '/draft')
    expect(card.getByRole('button', { name: tx('Deneme gönder') })).toBeDisabled()
    await user.click(card.getByRole('button', { name: tx('Vazgeç') }))
    await user.click(await screen.findByRole('button', { name: tx('Değişiklikleri at') }))
    expect(await screen.findByRole('button', { name: /^(Değiştir|Kur) - Webhook$/ })).toBeVisible()
    await open(tx('Webhook'))
    const reopened = within(await screen.findByRole('region', { name: tx('Webhook') }))
    await user.click(reopened.getByRole('button', { name: tx('Deneme gönder') }))
    expect(await screen.findByText(tx('Deneme sıraya alındı'))).toBeVisible()
    expect(reopened.getByText(/https:\/\/hooks\.example\.com\/…/)).toBeVisible()
    expect(api.testWebhookTransport).toHaveBeenCalledOnce()
  })

  it('shows no webhook mutating control below 1024 px', async () => {
    setViewportWidth(1023)
    serve(email(), webhook({ configured: true, enabled: true, endpoint: 'https://hooks.example.com/alerts', authentication: 'bearer', hasSecret: true }))
    renderPlatform(<PlatformNotificationTransportsPage />)
    await screen.findByText(tx('Webhook'))
    expect(screen.queryByRole('button', { name: /Değiştir|Kur|Deneme gönder/ })).not.toBeInTheDocument()
    expect(await axeViolations(document.body)).toEqual([])
    setViewportWidth(1440)
  })
})
