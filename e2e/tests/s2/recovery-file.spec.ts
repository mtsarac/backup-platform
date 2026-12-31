import { readFileSync } from 'node:fs'
import { expect, test } from '@playwright/test'
import { s, signInPlatform, watch } from './helpers'

const PEM_HEADER = ['-----BEGIN', 'ENCRYPTED', 'PRIVATE KEY-----'].join(' ')
const CODE = /^[A-HJ-NP-Z2-9]{4}(-[A-HJ-NP-Z2-9]{4}){7}$/

test('renews the platform recovery file and downloads the new PEM', async ({ page }) => {
  const problems = watch(page)
  await signInPlatform(page)
  await page.goto('/platform/recovery-file')
  await expect(page.getByRole('heading', { level: 1, name: 'Platform ayarları' })).toBeVisible()
  await page.getByLabel('Mevcut şifreniz').fill(s.accounts.platformAdmin.password)
  await page.getByRole('button', { name: 'Yeni dosya ve kod oluştur' }).click()
  await expect(page.getByText('Kurtarma dosyası yenilendi.')).toBeVisible()
  const code = await page.locator('code.font-mono').innerText()
  expect(code).toMatch(CODE)
  const downloadPromise = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Kurtarma dosyasını indir' }).click()
  const download = await downloadPromise
  expect(download.suggestedFilename()).toBe('backup-recovery-file.pem')
  const pem = readFileSync((await download.path())!, 'utf8')
  expect(pem.startsWith(PEM_HEADER)).toBe(true)
  expect(pem).toContain('-----END ENCRYPTED PRIVATE KEY-----')
  expect(problems).toEqual([])
})
