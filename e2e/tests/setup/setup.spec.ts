import { readFileSync } from 'node:fs'
import { expect, test } from '@playwright/test'

const ADMIN = { displayName: 'Setup Admin', login: 'setup.admin', email: 'setup.admin@example.test', password: 'Setup-Passw0rd!2026' }
const PEM_HEADER = ['-----BEGIN', 'ENCRYPTED', 'PRIVATE KEY-----'].join(' ')
const CODE = /^[A-HJ-NP-Z2-9]{4}(-[A-HJ-NP-Z2-9]{4}){7}$/

test.skip(process.env.E2E_STATE_FILE !== '.state-setup.json', 'Requires a fresh stack with setup pending; run e2e/setup-stack.sh and use its environment.')

test('first setup creates the PlatformAdmin through the screen, downloads the recovery file, then signs in', async ({ page }, testInfo) => {
  await page.goto('/')
  await expect(page).toHaveURL(/\/setup$/)
  await expect(page.getByRole('heading', { level: 1, name: 'İlk kurulum' })).toBeVisible()
  await page.getByLabel(/^Görünen ad/).fill(ADMIN.displayName)
  await page.getByLabel(/^Kullanıcı adı/).fill(ADMIN.login)
  await page.getByLabel(/^E-posta adresi/).fill(ADMIN.email)
  await page.getByLabel(/^Şifre( \*)?$/).fill(ADMIN.password)
  await page.getByRole('button', { name: 'İleri' }).click()
  await expect(page.getByRole('heading', { name: 'Kurtarma dosyası' })).toBeVisible()
  expect(await page.locator('code.font-mono').innerText()).toMatch(CODE)
  const downloadPromise = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Kurtarma dosyasını indir' }).click()
  const download = await downloadPromise
  expect(download.suggestedFilename()).toBe('backup-recovery-file.pem')
  const pemPath = testInfo.outputPath('backup-recovery-file.pem')
  await download.saveAs(pemPath)
  const pem = readFileSync(pemPath, 'utf8')
  expect(pem.startsWith(PEM_HEADER)).toBe(true)
  await page.getByRole('checkbox', { name: 'Kurtarma dosyasını indirdim ve kodu kaydettim.' }).check()
  await page.getByRole('button', { name: 'Kurulumu tamamla' }).click()
  await expect(page).toHaveURL(/\/login$/)
  await page.getByLabel('Kullanıcı adı').fill(ADMIN.login)
  await page.getByLabel('Şifre', { exact: true }).fill(ADMIN.password)
  await page.getByRole('button', { name: 'Giriş yap', exact: true }).click()
  await expect(page).toHaveURL(/\/platform/)
  await expect(page.getByRole('heading', { level: 1, name: 'Platform özeti' })).toBeVisible()
})
