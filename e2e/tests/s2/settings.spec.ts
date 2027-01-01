import { generateKeyPairSync } from 'node:crypto'
import { expect, test, type Page } from '@playwright/test'
import { enableAgentEnrollment } from '../../api'
import { createJob, enrollAgent } from '../../protocol-agent'
import { axeViolations, platformApi, seedIsolatedTenant, signInAs, uniq, watch, type IsolatedTenant } from './helpers'

let t: IsolatedTenant
let settingsUrl: string
let channelsApi: string

async function resetSettings() {
  const api = t.api
  const list = await api.call('GET', channelsApi)
  for (const c of list.items as { id: string; name: string }[]) {
    if (c.name.startsWith('e2e-s2-')) await api.call('DELETE', `${channelsApi}/${c.id}`, undefined, [200, 204, 404])
  }
  const profiles = (await api.call('GET', `/api/tenants/${t.tenantId}/bandwidth-profiles`)) as { id: string; name: string }[]
  await api.call('PUT', `/api/tenants/${t.tenantId}/upload-bandwidth/tenant`, { bytesPerSecond: null })
  await api.call('PUT', `/api/tenants/${t.tenantId}/upload-bandwidth/tenant/profile`, { profileId: null }, [200, 204])
  for (const p of profiles) {
    if (p.name.startsWith('e2e-s2-')) await api.call('DELETE', `/api/tenants/${t.tenantId}/bandwidth-profiles/${p.id}`, undefined, [200, 204, 404])
  }
  await api.call('DELETE', `/api/tenants/${t.tenantId}/encryption/recovery-key`, undefined, [200, 204, 404])
}

test.beforeAll(async () => {
  t = await seedIsolatedTenant('settings')
  await enableAgentEnrollment(await platformApi(), t.tenantId)
  settingsUrl = `/tenants/${t.tenantId}/settings`
  channelsApi = `/api/tenants/${t.tenantId}/notifications/channels`
  await resetSettings()
})

test.afterAll(async () => {
  if (t) {
    try { await resetSettings() } finally { await t.api.dispose() }
  }
})

const publicKeyPem = (bits: number) =>
  generateKeyPairSync('rsa', { modulusLength: bits }).publicKey.export({ type: 'spki', format: 'pem' }).toString()


const card = (page: Page, name: string) => page.getByRole('row').filter({ hasText: name })
const channelMenuItem = async (page: Page, name: string, item: string) => {
  await card(page, name).getByRole('button', { name: /^İşlemler - / }).first().click()
  await page.getByRole('menuitem', { name: item }).click()
}
const expectChannelMenuItem = async (page: Page, name: string, item: string) => {
  await card(page, name).getByRole('button', { name: /^İşlemler - / }).first().click()
  await expect(page.getByRole('menuitem', { name: item })).toBeVisible()
  await page.keyboard.press('Escape')
}

test.describe('in-app notifications (top-bar bell)', () => {
  test('shows unread security notification from initial password change, marks as read, persists across reload', async ({ page }) => {
    const fresh = await seedIsolatedTenant('bell')
    try {
      await signInAs(page, fresh.account)
      const problems = watch(page)
      await page.goto(`/tenants/${fresh.tenantId}/settings`)
      const bell = page.getByRole('button', { name: /^Bildirimler,? 1 okunmamış$/ })
      await expect(bell).toBeVisible()
      await bell.click()

      const panel = page.getByRole('dialog', { name: 'Bildirimler' })
      await expect(panel).toBeVisible()
      await expect(panel).toContainText('Hesap güvenliği')
      await expect(panel).toContainText('Zorunlu güvenlik bildirimi')
      expect(await axeViolations(page)).toEqual([])

      await expect(panel.getByText('Okunmamış', { exact: true })).toHaveCount(1)
      await panel.getByRole('button', { name: /^Okundu olarak işaretle/ }).click()
      await expect(panel.getByText('Okunmamış', { exact: true })).toHaveCount(0)
      await expect(page.getByRole('button', { name: /^Bildirimler,? 0 okunmamış$/ })).toBeVisible()

      await page.reload()
      await page.getByRole('button', { name: /^Bildirimler,? 0 okunmamış$/ }).click()
      const reopened = page.getByRole('dialog', { name: 'Bildirimler' })
      await expect(reopened).toContainText('Zorunlu güvenlik bildirimi')
      await expect(reopened.getByText('Okunmamış', { exact: true })).toHaveCount(0)
      expect(problems).toEqual([])
    } finally {
      await fresh.api.dispose()
    }
  })
})

test.describe('notification policy', () => {
  test('save persists across reload; every switch can be turned back and operated with keyboard', async ({ page }) => {
    await signInAs(page, t.account)
    const problems = watch(page)
    await page.goto(`${settingsUrl}/notifications`)
    await expect(page.getByRole('heading', { name: 'Bildirim politikası' })).toBeVisible()

    const enabled = page.getByRole('switch', { name: 'Bildirimler etkin' })
    const recovery = page.getByRole('checkbox', { name: 'Düzelme bildirimleri gönder' })
    await enabled.uncheck()
    await recovery.uncheck()
    await page.getByRole('button', { name: 'Politikayı kaydet' }).click()
    await expect(page.getByText('Politika kaydedildi.')).toBeVisible()
    await expect(page.getByText('Henüz kaydedilmedi')).toBeHidden()
    await page.reload()
    await expect(enabled).not.toBeChecked()
    await expect(recovery).not.toBeChecked()

    await enabled.focus()
    await page.keyboard.press('Space')
    await expect(enabled).toBeChecked()
    await recovery.check()
    await page.getByRole('button', { name: 'Politikayı kaydet' }).click()
    await expect(page.getByText('Politika kaydedildi.')).toBeVisible()
    await page.reload()
    await expect(enabled).toBeChecked()
    await expect(recovery).toBeChecked()
    expect(problems).toEqual([])
  })
})

test.describe('notification channels & deliveries history', () => {
  test('add dialog: submit needs name and target; rejects malformed email, non-https webhook and non-443 port; SMS hidden when flag off', async ({ page }) => {
    await signInAs(page, t.account)
    const problems = watch(page, [{ status: 400, path: /\/notifications\/channels$/ }])
    await page.goto(`${settingsUrl}/notifications`)
    await page.getByRole('button', { name: 'Kanal ekle' }).first().click()
    const dialog = page.getByRole('dialog')
    await expect(dialog.getByLabel('Tür').locator('option', { hasText: /SMS/i })).toHaveCount(0)

    const submit = dialog.getByRole('button', { name: 'Kanal ekle' })
    await expect(submit).toBeDisabled()
    await dialog.getByLabel('Ad', { exact: true }).fill(uniq('bad-mail'))
    await expect(submit).toBeDisabled()
    await dialog.getByLabel('E-posta adresi').fill('not-an-address')
    await expect(submit).toBeEnabled()
    await submit.click()
    await expect(dialog.getByRole('alert')).toBeVisible()

    await dialog.getByLabel('Tür').selectOption('webhook')
    await dialog.getByLabel('Web kancası adresi').fill('http://example.com/hook')
    await submit.click()
    await expect(dialog.getByRole('alert')).toBeVisible()

    await dialog.getByLabel('Web kancası adresi').fill('https://example.com:8443/hook')
    await submit.click()
    await expect(dialog.getByRole('alert')).toBeVisible()

    await dialog.getByRole('button', { name: 'Vazgeç' }).click()
    await expect(dialog).toBeHidden()
    expect(problems).toEqual([])
  })

  test('email channel: create, unconfirmed state, edit name & target, transport-off error on resend, disable/enable, delete', async ({ page }) => {
    test.setTimeout(90_000)
    await signInAs(page, t.account)
    const problems = watch(page, [{ status: 409, path: /\/notifications\/channels\/.*\/test$/ }])
    const name = uniq('mail')
    const renamed = `${name}-r`

    await page.goto(`${settingsUrl}/notifications`)
    await page.getByRole('button', { name: 'Kanal ekle' }).first().click()
    let dialog = page.getByRole('dialog')
    await dialog.getByLabel('Ad', { exact: true }).fill(name)
    await dialog.getByLabel('E-posta adresi').fill('e2e-s2@example.test')
    await dialog.getByRole('button', { name: 'Kanal ekle' }).click()
    await expect(dialog).toBeHidden()
    await expect(card(page, name)).toContainText('Adres onayı bekleniyor')
    await expect(card(page, name)).toContainText('Henüz gönderim yok')

    await page.reload()
    await page.goto(`${settingsUrl}/notifications`)
    await expect(card(page, name)).toBeVisible()

    await channelMenuItem(page, name, 'Düzenle')
    dialog = page.getByRole('dialog')
    await dialog.getByLabel('Ad', { exact: true }).fill(renamed)
    await dialog.getByLabel('E-posta adresi').fill('e2e-s2-updated@example.test')
    await dialog.getByRole('button', { name: 'Kaydet' }).click()
    await expect(dialog).toBeHidden()
    await expect(card(page, renamed)).toBeVisible()

    const platform = await platformApi()
    const initial = ((await platform.call('GET', '/api/platform/notification-transports')) as { email: Record<string, any> }).email
    const emailBody = async (enabled: boolean) => {
      const transports = await platform.call('GET', '/api/platform/notification-transports') as { email: { enabled: boolean; host: string; port: number; security: string; username?: string | null; fromAddress: string; fromName: string; version: string } }
      const emailBefore = transports.email
      return { enabled, host: emailBefore.host ?? 'bpe2e-mailpit', port: emailBefore.port ?? 1025, security: emailBefore.security ?? 'none', username: emailBefore.username ?? null, fromAddress: emailBefore.fromAddress ?? 'platform@e2e.test', fromName: emailBefore.fromName ?? 'E2E Platform', version: emailBefore.version }
    }
    await platform.call('PUT', '/api/platform/notification-transports/email', await emailBody(false))
    await channelMenuItem(page, renamed, 'Onay isteğini yeniden gönder')
    await expect(page.getByText('Bu kanal türü için platform aktarımı yapılandırılmamış. Platform yöneticisine başvurun.')).toBeVisible()
    await platform.call('PUT', '/api/platform/notification-transports/email', await emailBody(initial.enabled))
    await platform.dispose()

    await channelMenuItem(page, renamed, 'Devre dışı bırak')
    await expectChannelMenuItem(page, renamed, 'Etkinleştir')
    await page.reload()
    await page.goto(`${settingsUrl}/notifications`)
    await channelMenuItem(page, renamed, 'Etkinleştir')
    await expectChannelMenuItem(page, renamed, 'Devre dışı bırak')

    await channelMenuItem(page, renamed, 'Sil')
    dialog = page.getByRole('alertdialog')
    await expect(dialog.getByRole('button', { name: 'Kanalı sil' })).toBeDisabled()
    await dialog.getByRole('textbox').fill(renamed)
    await dialog.getByRole('button', { name: 'Kanalı sil' }).click()
    await expect(dialog).toBeHidden()
    await expect(card(page, renamed)).toHaveCount(0)
    expect(problems).toEqual([])
  })

  test('webhook channel: secret lifecycle, test send, deliveries history search/filters/persistence after channel deletion', async ({ page }) => {
    test.setTimeout(90_000)
    await signInAs(page, t.account)
    const problems = watch(page)
    const name = uniq('hook')

    await page.goto(`${settingsUrl}/notifications`)
    await page.getByRole('button', { name: 'Kanal ekle' }).first().click()
    let dialog = page.getByRole('dialog')
    await dialog.getByLabel('Tür').selectOption('webhook')
    await dialog.getByLabel('Ad', { exact: true }).fill(name)
    await dialog.getByLabel('Web kancası adresi').fill('https://hooks.example.com/e2e-s2')
    await dialog.getByLabel('Gizli anahtar').fill('s2-hook-secret')
    await dialog.getByRole('button', { name: 'Kanal ekle' }).click()
    await expect(dialog).toBeHidden()
    await expect(card(page, name)).toContainText('Webhook')

    await expectChannelMenuItem(page, name, 'Gizli anahtarı temizle')
    await channelMenuItem(page, name, 'Gizli anahtarı temizle')
    await page.getByRole('alertdialog').getByRole('button', { name: 'Gizli anahtarı temizle' }).click()
    await expectChannelMenuItem(page, name, 'Düzenle')

    // Re-add secret via Edit dialog
    await channelMenuItem(page, name, 'Düzenle')
    dialog = page.getByRole('dialog')
    await dialog.getByLabel('Gizli anahtar').fill('s2-hook-secret-2')
    await dialog.getByRole('button', { name: 'Kaydet' }).click()
    await expect(dialog).toBeHidden()
    await expectChannelMenuItem(page, name, 'Gizli anahtarı temizle')

    await channelMenuItem(page, name, 'Test gönder')
    await expect(page.getByText(/Test bildirimi kuyruğa alındı/)).toBeVisible()

    // Deliveries screen: search, filters, technical details
    await page.goto(`${settingsUrl}/deliveries`)
    const item = page.getByRole('row').filter({ hasText: name }).first()
    await expect(item).toContainText('Test bildirimi')
    await page.getByLabel('Gönderim ara').fill(name)
    await expect(item).toBeVisible()
    await page.getByRole('button', { name: /^Kanal türü/ }).first().click()
    await page.getByRole('button', { name: 'Webhook', exact: true }).click()
    await page.getByRole('button', { name: /^Olay türü/ }).first().click()
    await page.getByRole('button', { name: 'Test bildirimi', exact: true }).click()
    await expect(item).toBeVisible()
    await item.getByRole('button', { name: /^İşlemler - / }).first().click()
    await page.getByRole('menuitem', { name: 'Teknik ayrıntılar' }).click()
    const details = page.getByRole('dialog', { name: 'Teknik ayrıntılar' })
    await expect(details).toContainText('Gönderim kimliği')
    await details.getByRole('button', { name: 'Kapat' }).last().click()

    // Deleting the channel preserves its delivery history record
    await page.goto(`${settingsUrl}/notifications`)
    await channelMenuItem(page, name, 'Sil')
    dialog = page.getByRole('alertdialog')
    await dialog.getByRole('textbox').fill(name)
    await dialog.getByRole('button', { name: 'Kanalı sil' }).click()
    await expect(dialog).toBeHidden()

    await page.goto(`${settingsUrl}/deliveries`)
    await expect(page.getByRole('row').filter({ hasText: name }).first()).toBeVisible()
    expect(problems).toEqual([])
  })

  test('populated /settings?tab=deliveries passes axe definition-list rule (#283)', async ({ page }) => {
    await signInAs(page, t.account)
    await page.goto(`${settingsUrl}/deliveries`)
    await expect(page.getByRole('listitem').first()).toBeVisible()
    expect(await axeViolations(page)).toEqual([])
  })
})

test.describe('upload bandwidth (static limits, profiles, per-agent & per-job limits)', () => {
  test('static limit validation, save, persistence after reload, back to unlimited', async ({ page }) => {
    await signInAs(page, t.account)
    const problems = watch(page)
    await page.goto(`${settingsUrl}/bandwidth`)
    await page.getByRole('button', { name: `Düzenle: ${t.tenantName}` }).click()
    const dialog = page.getByRole('dialog')
    const save = dialog.getByRole('button', { name: 'Kaydet' })
    await dialog.getByLabel('Sınırsız (sınır yok)').uncheck()
    for (const bad of ['0,1', '800001', 'abc', '']) {
      await dialog.getByLabel('Hız sınırı').fill(bad)
      await expect(save, `limit "${bad}"`).toBeDisabled()
    }
    await dialog.getByLabel('Hız sınırı').fill('50')
    await expect(save).toBeEnabled()
    await save.click()
    await expect(dialog).toBeHidden()
    await expect(page.getByRole('region', { name: 'Yükleme hızı sınırı' })).toContainText('50 Mbit/sn')
    await page.reload()
    await expect(page.getByRole('region', { name: 'Yükleme hızı sınırı' })).toContainText('50 Mbit/sn')

    await page.getByRole('button', { name: `Düzenle: ${t.tenantName}` }).click()
    await page.getByRole('dialog').getByLabel('Sınırsız (sınır yok)').check()
    await page.getByRole('dialog').getByRole('button', { name: 'Kaydet' }).click()
    await expect(page.getByRole('dialog')).toBeHidden()
    await expect(page.getByRole('region', { name: 'Yükleme hızı sınırı' })).toContainText('Sınırsız')
    await page.reload()
    await expect(page.getByRole('region', { name: 'Yükleme hızı sınırı' })).toContainText('Sınırsız')
    expect(problems).toEqual([])
  })

  test('bandwidth profiles CRUD (rate window + pause window), tenant assignment, reload persistence, and per-agent/per-job limits', async ({ page }) => {
    test.setTimeout(90_000)
    await signInAs(page, t.account)
    const problems = watch(page)
    const profName = uniq('prof')


    await page.goto(`${settingsUrl}/bandwidth`)
    await expect(page.getByText(/Henüz profil yok/)).toBeVisible()
    await page.getByText('Geçerli sınır').click()
    await expect(page.getByText(/Sınırlanmayanlar:/)).toBeVisible()
    await page.getByRole('button', { name: 'Yeni profil' }).click()
    let dialog = page.getByRole('dialog')
    await expect(dialog.getByRole('button', { name: 'Kaydet' })).toBeDisabled()
    await dialog.getByLabel('Profil adı').fill(profName)

    // Identical start and end time blocks adding window
    await dialog.getByLabel('Başlangıç').fill('09:00')
    await dialog.getByLabel('Bitiş').fill('09:00')
    await expect(dialog.getByRole('button', { name: /Pencereyi listeye ekle/i })).toBeDisabled()

    // Add rate-limited window (Monday 09:00-18:00, 25 Mbit/sn)
    await dialog.getByLabel('Bitiş').fill('18:00')
    await dialog.getByLabel('Hız limiti').fill('25')
    await dialog.getByRole('button', { name: /Pencereyi listeye ekle/i }).click()
    await expect(dialog.getByText(/Tanımlı pencereler \(1\)/i)).toBeVisible()

    // Add pause window (Saturday 12:00-13:00)
    await dialog.getByLabel('Pencere davranışı').selectOption('pause')
    await dialog.getByLabel('Gün').selectOption('6')
    await dialog.getByLabel('Başlangıç').fill('12:00')
    await dialog.getByLabel('Bitiş').fill('13:00')
    await dialog.getByRole('button', { name: /Pencereyi listeye ekle/i }).click()
    await expect(dialog.getByText(/Tanımlı pencereler \(2\)/i)).toBeVisible()

    await dialog.getByRole('button', { name: 'Kaydet' }).click()
    await expect(dialog).toBeHidden()
    await expect(page.getByRole('row').filter({ hasText: profName })).toBeVisible()
    await expect(page.getByText(/Aktarımı duraklat/)).toBeVisible()

    const limitSection = page.getByRole('region', { name: 'Yükleme hızı sınırı' })
    await limitSection.getByRole('button', { name: 'Profil ata' }).click()
    dialog = page.getByRole('dialog')
    await dialog.getByLabel('Bant genişliği profili').selectOption({ label: profName })
    await dialog.getByRole('button', { name: 'Kaydet' }).click()
    await expect(dialog).toBeHidden()
    await expect(limitSection).toContainText(`Atanan profil: ${profName}`)
    await page.reload()
    await expect(limitSection).toContainText(`Atanan profil: ${profName}`)

    // Unassign profile
    await limitSection.getByRole('button', { name: 'Profil ata' }).click()
    await page.getByRole('dialog').getByLabel('Bant genişliği profili').selectOption('')
    await page.getByRole('dialog').getByRole('button', { name: 'Kaydet' }).click()
    await expect(limitSection).not.toContainText(`Atanan profil: ${profName}`)

    // Delete profile
    await page.getByRole('row').filter({ hasText: profName }).getByRole('button', { name: /^İşlemler - / }).click()
    await page.getByRole('menuitem', { name: 'Sil' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Profili sil' }).click()
    await expect(page.getByRole('row').filter({ hasText: profName })).toHaveCount(0)
    // Seed a protocol agent + backup job to test per-agent & per-job bandwidth forms & persistence
    const agentHost = uniq('bw-agent')
    const jobName = uniq('bw-job')
    const s5Like = { tenantId: t.tenantId, tenantName: t.tenantName, account: t.account, tenant: t.api, platform: await platformApi() }
    const agent = await enrollAgent(s5Like, agentHost)
    try {
      const jobId = await createJob(s5Like, agent, jobName)

      await page.goto(`/tenants/${t.tenantId}/agents/${agent.agentId}`)
      await page.getByRole('button', { name: 'Düzenle: Yükleme hızı sınırı' }).click()
      dialog = page.getByRole('dialog')
      await dialog.getByLabel('Sınırsız (sınır yok)').uncheck()
      await dialog.getByLabel('Hız sınırı').fill('20')
      await dialog.getByRole('button', { name: 'Kaydet' }).click()
      await expect(dialog).toBeHidden()
      await expect(page.getByText('20 Mbit/sn')).toBeVisible()
      await page.reload()
      await expect(page.getByText('20 Mbit/sn')).toBeVisible()

      await page.goto(`/tenants/${t.tenantId}/backup-jobs/${jobId}`)
      await page.getByRole('button', { name: 'Değiştir: Yükleme hızı sınırı' }).click()
      await page.getByRole('button', { name: `Düzenle: ${jobName}` }).click()
      dialog = page.getByRole('dialog')
      await dialog.getByLabel('Sınırsız (sınır yok)').uncheck()
      await dialog.getByLabel('Hız sınırı').fill('15')
      await dialog.getByRole('button', { name: 'Kaydet' }).click()
      await expect(dialog).toBeHidden()
      await expect(page.getByText('15 Mbit/sn')).toBeVisible()
      await page.reload()
      await expect(page.getByText('15 Mbit/sn')).toBeVisible()
    } finally { await agent.ctx.dispose() }
    expect(problems).toEqual([])
  })

  test('editing a bandwidth profile with windows succeeds instead of throwing 500 (#286)', async ({ page }) => {
    await signInAs(page, t.account)
    const name = uniq('prof-edit')
    await page.goto(`${settingsUrl}/bandwidth?tab=profiles`)
    await page.getByRole('button', { name: 'Yeni profil' }).click()
    let dialog = page.getByRole('dialog')
    await dialog.getByLabel('Profil adı').fill(name)
    await dialog.getByRole('button', { name: /Pencereyi listeye ekle/i }).click()
    await dialog.getByRole('button', { name: 'Kaydet' }).click()
    await expect(dialog).toBeHidden()

    await page.getByRole('row').filter({ hasText: name }).getByRole('button', { name: /^İşlemler - / }).click()
    await page.getByRole('menuitem', { name: 'Düzenle' }).click()
    dialog = page.getByRole('dialog')
    await dialog.getByLabel('Profil adı').fill(`${name}-r`)
    await dialog.getByRole('button', { name: 'Kaydet' }).click()
    await expect(dialog).toBeHidden()
    await expect(page.getByRole('row').filter({ hasText: `${name}-r` })).toBeVisible()
  })
})

test.describe('recovery key', () => {
  test('rejects text, private keys (paste & file) and 2048-bit keys; accepts 4096-bit key via paste and PEM file upload, persists and removes', async ({ page }) => {
    test.setTimeout(90_000)
    await signInAs(page, t.account)
    const problems = watch(page, [{ status: 400, path: /\/encryption\/recovery-key$/ }])

    await page.goto(`${settingsUrl}/recovery-key`)
    await page.getByText('Gelişmiş').click()
    const pem = page.getByLabel('Genel anahtar (PEM)')
    const save = page.getByRole('button', { name: 'Anahtarı kaydet' })
    await expect(save).toBeDisabled()

    await pem.fill('not a key')
    await save.click()
    await expect(page.getByText('Yalnızca PEM biçiminde bir genel anahtar yükleyin veya yapıştırın.')).toBeVisible()

    await pem.fill('-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----')
    await save.click()
    await expect(page.getByText(/Özel anahtar kabul edilmez\./)).toBeVisible()
    await expect(pem).toHaveValue('')

    await page.getByLabel('Genel anahtar dosyası').setInputFiles({
      name: 'private.pem',
      mimeType: 'application/x-pem-file',
      buffer: Buffer.from('-----BEGIN RSA PRIVATE KEY-----\nsecret\n-----END RSA PRIVATE KEY-----', 'utf8'),
    })
    await expect(page.getByText(/Özel anahtar kabul edilmez\./)).toBeVisible()
    await expect(pem).toHaveValue('')

    await pem.fill(publicKeyPem(2048))
    await save.click()
    await expect(page.getByRole('alert').first()).toBeVisible()
    await expect(page.getByText('Kurtarma anahtarınız kaydedildi.')).toBeHidden()

    // Save valid 4096-bit key via paste
    await pem.fill(publicKeyPem(4096))
    await save.click()
    await expect(page.getByText('Kurtarma anahtarınız kaydedildi. Sonraki şifreli yedeklere eklenir.')).toBeVisible()
    await page.reload()
    await expect(page.getByText('Kurtarma anahtarınız eklenmiş.')).toBeVisible()

    // Replace key via .pem file upload & verify persistence
    await page.getByText('Gelişmiş').click()
    await page.getByLabel('Genel anahtar dosyası').setInputFiles({
      name: 'recovery.pem',
      mimeType: 'application/x-pem-file',
      buffer: Buffer.from(publicKeyPem(4096), 'utf8'),
    })
    await page.getByRole('button', { name: 'Anahtarı değiştir' }).click()
    await expect(page.getByText('Kurtarma anahtarınız kaydedildi. Sonraki şifreli yedeklere eklenir.')).toBeVisible()
    await page.reload()
    await expect(page.getByText('Kurtarma anahtarınız eklenmiş.')).toBeVisible()

    // Remove recovery key with typed workspace name confirmation
    await page.getByRole('button', { name: 'Anahtarı kaldır' }).click()
    const dialog = page.getByRole('alertdialog')
    await expect(dialog.getByRole('button', { name: 'Kaldır' })).toBeDisabled()
    await dialog.getByRole('textbox').fill(t.tenantName)
    await dialog.getByRole('button', { name: 'Kaldır' }).click()
    await expect(page.getByText('Kendi kurtarma anahtarınız yok.')).toBeVisible()
    await page.reload()
    await expect(page.getByText('Kendi kurtarma anahtarınız yok.')).toBeVisible()
    expect(problems).toEqual([])
  })
})
