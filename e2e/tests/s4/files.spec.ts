import { expect, test } from '@playwright/test'
import { activeAgent, createFileJobViaWizard, expectRestoreSucceeded, fileHash, lockRemoteFile, quote, readyRestoreFolder, signIn, sourceDirectory, watchErrors, windows } from './support'

test('Windows file backup and restore preserve file contents', async ({ page }) => {
  test.setTimeout(180_000)
  const active = await activeAgent()
  await signIn(page, active)
  const errors = watchErrors(page)
  const file = `s4-${Date.now()}.txt`
  await windows(`New-Item -ItemType Directory -Force -Path ${quote(sourceDirectory)} | Out-Null; [IO.File]::WriteAllText(${quote(`${sourceDirectory}\\${file}`)}, 'Windows S4 backup fixture')`)
  const name = `e2e-s4-files-${Date.now()}`
  await createFileJobViaWizard(page, active, name, 's4files', file)
  await expect(page).toHaveURL(new RegExp(`/tenants/${active.tenantId}/backup-jobs`))
  await page.getByRole('link', { name, exact: true }).click()
  await page.getByRole('button', { name: 'Şimdi yedekle' }).click()
  await page.getByRole('link', { name: 'Denemeyi aç' }).click()
  await expect(page.getByRole('link', { name: 'Geri yükle', exact: true })).toBeVisible({ timeout: 120_000 })
  await page.getByRole('link', { name: 'Geri yükle', exact: true }).click()
  await page.getByRole('button', { name: 'Devam et →' }).click()
  await page.getByRole('button', { name: 'Devam et →' }).click()
  await page.getByRole('button', { name: 'Dosyaları geri yükle' }).click({ timeout: 90_000 })
  await expect(page).toHaveURL(/\/restores\//)
  await expectRestoreSucceeded(page, 90_000)
  const readyFolder = await readyRestoreFolder(page)
  expect(await fileHash(`${readyFolder}\\${file}`)).toBe(await fileHash(`${sourceDirectory}\\${file}`))
  expect(errors).toEqual([])
})

test('locked file is skipped and listed while administrator-only file is backed up and restored with checksums', async ({ page }) => {
  test.setTimeout(240_000)
  const active = await activeAgent()
  await signIn(page, active)
  const errors = watchErrors(page)
  const stamp = Date.now()
  const normal = `s4-normal-${stamp}.txt`
  const admin = `s4-admin-${stamp}.txt`
  const locked = `s4-locked-${stamp}.txt`
  await windows(`
    New-Item -ItemType Directory -Force -Path ${quote(sourceDirectory)} | Out-Null
    [IO.File]::WriteAllText(${quote(`${sourceDirectory}\\${normal}`)}, 'normal fixture ${stamp}')
    [IO.File]::WriteAllText(${quote(`${sourceDirectory}\\${admin}`)}, 'administrator fixture ${stamp}')
    [IO.File]::WriteAllText(${quote(`${sourceDirectory}\\${locked}`)}, 'locked fixture ${stamp}')
    & icacls.exe ${quote(`${sourceDirectory}\\${admin}`)} /inheritance:r /grant:r '*S-1-5-32-544:(R)' '*S-1-5-18:(R)' /Q | Out-Null`)
  const lock = await lockRemoteFile(`${sourceDirectory}\\${locked}`)
  try {
    const name = `e2e-s4-files-skipped-${stamp}`
    await createFileJobViaWizard(page, active, name, 's4files', [normal, admin, locked])
    await expect(page).toHaveURL(new RegExp(`/tenants/${active.tenantId}/backup-jobs`))
    await page.getByRole('link', { name, exact: true }).click()
    await page.getByRole('button', { name: 'Şimdi yedekle' }).click()
    await page.getByRole('link', { name: 'Denemeyi aç' }).click()
    await expect(page.getByRole('link', { name: 'Geri yükle', exact: true })).toBeVisible({ timeout: 120_000 })
    await expect(page.getByText('Uyarılı')).toBeVisible()
    await expect(page.getByText('1 dosya alınamadı').first()).toBeVisible()
    await expect(page.getByText(`${locked} - Başka bir program kullanıyor`)).toBeVisible()
    await page.getByRole('link', { name: 'Geri yükle', exact: true }).click()
    await page.getByRole('button', { name: 'Devam et →' }).click()
    await page.getByRole('button', { name: 'Devam et →' }).click()
    await page.getByRole('button', { name: 'Dosyaları geri yükle' }).click({ timeout: 90_000 })
    await expect(page).toHaveURL(/\/restores\//)
    await expectRestoreSucceeded(page, 90_000)
    const readyFolder = await readyRestoreFolder(page)
    expect(await fileHash(`${readyFolder}\\${normal}`)).toBe(await fileHash(`${sourceDirectory}\\${normal}`))
    expect(await fileHash(`${readyFolder}\\${admin}`)).toBe(await fileHash(`${sourceDirectory}\\${admin}`))
    expect(await windows(`if (Test-Path ${quote(`${readyFolder}\\${locked}`)}) { throw 'Locked file unexpectedly restored' }; 'absent'`)).toContain('absent')
    expect(errors).toEqual([])
  } finally {
    await lock.release()
  }
})
