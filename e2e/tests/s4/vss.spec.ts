import { expect, test } from '@playwright/test'
import { activeAgent, createFileJobViaWizard, expectRestoreSucceeded, fileHash, lockRemoteFile, quote, readyRestoreFolder, signIn, sourceDirectory, watchErrors, windows } from './support'

test('VSS backs up and restores an exclusively locked Windows file', async ({ page }) => {
  test.setTimeout(240_000)
  const active = await activeAgent()
  const file = `s4-vss-${Date.now()}.txt`
  const path = `${sourceDirectory}\\${file}`
  await windows(`
    $key = 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\BackupAgent'
    $env = @((Get-ItemProperty $key).Environment | Where-Object { $_ -notmatch '^(Features__windowsVss|Agent__Backup__FileSources__s4vss__)' })
    Set-ItemProperty $key Environment ($env + @('Features__windowsVss=true', ${quote(`Agent__Backup__FileSources__s4vss__RootDirectory=${sourceDirectory}`)}, 'Agent__Backup__FileSources__s4vss__SnapshotKind=Vss'))
    if (-not (Get-LocalGroupMember 'Backup Operators' | Where-Object Name -eq 'NT SERVICE\\BackupAgent')) { Add-LocalGroupMember 'Backup Operators' 'NT SERVICE\\BackupAgent' }
    Restart-Service BackupAgent
    [IO.File]::WriteAllText(${quote(path)}, 'VSS locked file fixture')`)
  let readyFolder = ''
  const lock = await lockRemoteFile(path)
  try {
    await signIn(page, active)
    const errors = watchErrors(page)
    const name = `e2e-s4-vss-${Date.now()}`
    await createFileJobViaWizard(page, active, name, 's4vss', file)
    await expect(page).toHaveURL(new RegExp(`/tenants/${active.tenantId}/backup-jobs`))
    await page.getByRole('link', { name, exact: true }).click()
    await page.getByRole('button', { name: 'Şimdi yedekle' }).click()
    await page.getByRole('link', { name: 'Denemeyi aç' }).click()
    await expect(page.getByRole('link', { name: 'Geri yükle', exact: true })).toBeVisible({ timeout: 120_000 })
    await page.getByRole('link', { name: 'Geri yükle', exact: true }).click()
    await page.getByRole('button', { name: 'Devam et →' }).click()
    await page.getByRole('button', { name: 'Devam et →' }).click()
    await page.getByRole('button', { name: 'Dosyaları geri yükle' }).click({ timeout: 90_000 })
    await expectRestoreSucceeded(page, 90_000)
    readyFolder = await readyRestoreFolder(page)
    expect(errors).toEqual([])
  } finally {
    await lock.release()
  }
  await expect(async () => {
    const unlocked = await windows(`$f=[IO.File]::Open(${quote(path)},'Open','ReadWrite','None'); $f.Dispose(); 'unlocked'`)
    expect(unlocked.trim()).toBe('unlocked')
  }).toPass({ timeout: 15_000 })
  expect(await fileHash(`${readyFolder}\\${file}`)).toBe(await fileHash(path))
})
