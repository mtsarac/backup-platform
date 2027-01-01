import { execFile, spawn } from 'node:child_process'
import { existsSync } from 'node:fs'
import { resolve } from 'node:path'
import { promisify } from 'node:util'
import { setTimeout as sleep } from 'node:timers/promises'
import { expect, type Page } from '@playwright/test'
import { Api } from '../../api'
import { state } from '../../state'

const run = promisify(execFile)
export const password = 'E2e-S4-Passw0rd!2026'
export const quote = (value: string) => `'${value.replaceAll("'", "''")}'`
export type Active = { tenantId: string; login: string; agentId: string; name: string }
export type DbCredential = { user: string; password: string; port: number }

/** Runs PowerShell on the Windows VM; never echoes the script, which may carry credentials. */
export async function windows(script: string): Promise<string> {
  try {
    const { stdout } = await run('ssh', ['-o', 'BatchMode=yes', 'virtual-win11', 'powershell', '-NoProfile', '-NonInteractive', '-EncodedCommand', Buffer.from(`$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; ${script}`, 'utf16le').toString('base64')], { timeout: 90_000 })
    return stdout
  } catch { throw new Error('Windows VM command failed; inspect the VM without exposing credentials') }
}

/** The newest enrolled, online S4 Windows agent and the tenant user the enrollment spec created for it. */
export async function activeAgent(): Promise<Active> {
  const platform = await Api.signIn(state().accounts.platformAdmin)
  const tenants = await platform.call('GET', '/api/platform/tenants?search=e2e-s4-&pageSize=100')
  await platform.dispose()
  // Only enrollment tenants (`e2e-s4-<timestamp>`) have a matching `e2e.s4.<timestamp>` user; other S4 tenants would only add failed logins.
  const enrolled = tenants.items.filter((tenant: { name: string }) => /^e2e-s4-\d+$/.test(tenant.name)).sort((a: { name: string }, b: { name: string }) => b.name.localeCompare(a.name))
  for (const tenant of enrolled) {
    const login = `e2e.s4.${tenant.name.slice('e2e-s4-'.length)}`
    const api = await Api.signIn({ login, password })
    const agents = await api.call('GET', `/api/tenants/${tenant.tenantId}/agents`)
    await api.dispose()
    const agent = agents.find((item: { connectivity: string }) => item.connectivity === 'online')
    if (agent) return { tenantId: tenant.tenantId, login, agentId: agent.agentId, name: agent.hostName }
  }
  throw new Error('An enrolled, online S4 Windows agent is required')
}

async function credentialFilePath(): Promise<string> {
  if (process.env.BP_CREDENTIAL_FILE) return process.env.BP_CREDENTIAL_FILE
  if (existsSync('../docs/test-cred.yaml')) return '../docs/test-cred.yaml'
  const { stdout } = await run('git', ['rev-parse', '--path-format=absolute', '--git-common-dir'])
  return resolve(stdout.trim(), '../docs/test-cred.yaml')
}

export async function dbCredential(engine: 'postgresql' | 'mssql'): Promise<DbCredential> {
  const path = await credentialFilePath()
  const { stdout } = await run('python3', ['-c', 'import json,sys,yaml; print(json.dumps(yaml.safe_load(open(sys.argv[1]))["windows11_vm"][sys.argv[2]]))', path, engine])
  const value: unknown = JSON.parse(stdout)
  if (!value || typeof value !== 'object' || !('user' in value) || typeof value.user !== 'string' || !('password' in value) || typeof value.password !== 'string' || !('port' in value) || typeof value.port !== 'number') throw new Error('Invalid Windows database credentials')
  return { user: value.user, password: value.password, port: value.port }
}

export async function expectRestoreSucceeded(page: Page, timeout = 180_000): Promise<void> {
  await expect(page.locator('header [data-slot="page-meta"]')).toContainText('Başarılı', { timeout })
}

export async function readyRestoreFolder(page: Page): Promise<string> {
  const notice = page.getByText(/^Dosyalar şu klasörde: /)
  await expect(notice).toBeVisible({ timeout: 30_000 })
  const match = (await notice.textContent())?.match(/^Dosyalar şu klasörde: (.+)$/)
  if (!match) throw new Error('Ready restore folder notice is missing a path')
  return match[1]!.trim()
}

export async function fileHash(path: string): Promise<string> {
  const output = await windows(`(Get-FileHash ${quote(path)} -Algorithm SHA256).Hash`)
  const hash = output.split(/\s+/).find(part => /^[0-9A-Fa-f]{64}$/.test(part))
  if (!hash) throw new Error(`No SHA-256 hash returned for ${path}`)
  return hash.toUpperCase()
}

async function removeRemotePid(pidPath: string): Promise<void> {
  try {
    await windows(`if (Test-Path ${quote(pidPath)}) { Remove-Item ${quote(pidPath)} -Force }`)
  } catch {
    return
  }
}

export async function lockRemoteFile(path: string): Promise<{ release: () => Promise<void> }> {
  const pidPath = `${path}.pid`
  const locker = `$f=[IO.File]::Open(${quote(path)},'Open','ReadWrite','None'); try { [IO.File]::WriteAllText(${quote(pidPath)}, "$PID"); Start-Sleep -Seconds 600 } finally { $f.Dispose() }`
  const process = spawn('ssh', ['-o', 'BatchMode=yes', 'virtual-win11', 'powershell', '-NoProfile', '-NonInteractive', '-EncodedCommand', Buffer.from(locker, 'utf16le').toString('base64')], { stdio: 'ignore' })
  try {
    await expect(async () => {
      const state = await windows(`if (-not (Test-Path ${quote(pidPath)})) { throw 'Locker not ready' }; try { $f=[IO.File]::Open(${quote(path)},'Open','ReadWrite','None'); $f.Dispose(); 'unlocked' } catch { 'locked' }`)
      expect(state.trim()).toBe('locked')
    }).toPass({ timeout: 15_000 })
  } catch (error) {
    await removeRemotePid(pidPath)
    process.kill()
    throw error
  }
  return {
    async release() {
      try {
        await windows(`if (Test-Path ${quote(pidPath)}) { $lockerPid = [int](Get-Content ${quote(pidPath)} -ErrorAction SilentlyContinue); if (Get-Process -Id $lockerPid -ErrorAction SilentlyContinue) { Stop-Process -Id $lockerPid -ErrorAction SilentlyContinue }; Remove-Item ${quote(pidPath)} -Force -ErrorAction SilentlyContinue }`)
      } finally {
        process.kill()
      }
    },
  }
}

export async function signIn(page: Page, active: Active) {
  await page.goto('/login')
  await page.locator('input[autocomplete="username"], input[type="text"]').first().fill(active.login)
  await page.locator('input[type="password"]').fill(password)
  await page.locator('button[type="submit"]').click()
  await page.waitForURL(new RegExp(`/tenants/${active.tenantId}`))
}

/** Collects console errors and unexpected failed or 4xx/5xx requests; assert `toEqual([])` at the end. */
export function watchErrors(page: Page): string[] {
  const errors: string[] = []
  page.on('pageerror', error => { if (!error.message.includes('due to access control checks')) errors.push(error.message) })
  page.on('console', message => { if (message.type() === 'error' && !message.text().startsWith('React Router caught the following error during render') && message.text() !== 'JSHandle@object' && !message.text().includes('Loading failed for the module') && !message.text().includes('Importing a module script failed') && !message.text().includes('scroll-linked positioning')) errors.push(message.text()) })
  page.on('requestfailed', request => { if (!/abort|cancel/i.test(request.failure()?.errorText ?? '')) errors.push(`${request.method()} ${request.url()}: ${request.failure()?.errorText}`) })
  page.on('response', response => { if (response.status() >= 400) errors.push(`${response.status()} ${response.url()}`) })
  return errors
}

const psql = "'C:\\Program Files\\PostgreSQL\\18\\bin\\psql.exe'"
/** Runs a statement on the VM database through the real client, returning trimmed output. Credentials stay in the SSH payload. */
export async function sql(engine: 'postgresql' | 'mssql', credential: DbCredential, database: string, statement: string): Promise<string> {
  const script = engine === 'postgresql'
    ? `$env:PGPASSWORD=${quote(credential.password)}; $o=& ${psql} -h 127.0.0.1 -U ${quote(credential.user)} -d ${quote(database)} -v ON_ERROR_STOP=1 -tAc ${quote(statement)}; if ($LASTEXITCODE) { exit $LASTEXITCODE }; $o`
    : `$env:SQLCMDPASSWORD=${quote(credential.password)}; $o=& sqlcmd -S 127.0.0.1,${credential.port} -U ${quote(credential.user)} -C -b -h -1 -W -d ${quote(database)} -Q ${quote(`SET NOCOUNT ON; ${statement}`)}; if ($LASTEXITCODE) { exit $LASTEXITCODE }; $o`
  return (await windows(script)).replace(/#< CLIXML[\s\S]*$/, '').trim()
}

export async function createFixtureDatabase(engine: 'postgresql' | 'mssql', credential: DbCredential, database: string) {
  await sql(engine, credential, engine === 'postgresql' ? 'postgres' : 'master', engine === 'postgresql' ? `CREATE DATABASE ${database}` : `CREATE DATABASE [${database}]`)
  await sql(engine, credential, database, engine === 'postgresql'
    ? "CREATE TABLE s4_items(id int primary key, value text); INSERT INTO s4_items VALUES (1,'one'),(2,'two'),(3,'three')"
    : "CREATE TABLE s4_items(id int primary key, value nvarchar(40)); INSERT INTO s4_items VALUES (1,'one'),(2,'two'),(3,'three')")
}

export async function dropDatabase(engine: 'postgresql' | 'mssql', credential: DbCredential, database: string) {
  await sql(engine, credential, engine === 'postgresql' ? 'postgres' : 'master', engine === 'postgresql' ? `DROP DATABASE IF EXISTS ${database}` : `IF DB_ID('${database}') IS NOT NULL BEGIN ALTER DATABASE [${database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [${database}] END`)
}

async function openCredentialForm(page: Page) {
  const userField = page.getByLabel('Veritabanı kullanıcı adı')
  const summary = page.getByText('Giriş bilgilerini değiştir', { exact: true })
  await expect(userField.or(summary).first()).toBeVisible({ timeout: 60_000 })
  if (await summary.isVisible() && !(await userField.isVisible())) await summary.click()
  await expect(userField).toBeVisible()
}

async function waitManualCooldown(active: Active) {
  const api = await Api.signIn({ login: active.login, password })
  try {
    for (let i = 0; i < 15; i++) {
      const list = await api.call('GET', `/api/tenants/${active.tenantId}/discovery/agents`)
      const status = list.items.find((item: { agentId: string }) => item.agentId === active.agentId)
      if (!status || status.scanState === 'Idle') break
      await sleep(1000)
    }
  } finally { await api.dispose() }
  await sleep(5500)
}

/** Exercises UI discovery inventory, credential validation + auth failure + happy path, job creation, and execution. */
export async function discoverConfigureAndRun(page: Page, active: Active, engine: 'postgresql' | 'mssql', credential: DbCredential, database: string, name: string) {
  await waitManualCooldown(active)
  await page.goto(`/tenants/${active.tenantId}/agents/databases`)
  const linkPattern = engine === 'postgresql' ? /PostgreSQL/ : /SQL Server/
  await expect(page.getByRole('link', { name: linkPattern }).first()).toBeVisible({ timeout: 30_000 })
  await page.getByRole('link', { name: linkPattern }).first().click()
  await expect(page).toHaveURL(/\/discovery\/instances\//)

  await openCredentialForm(page)
  await page.getByLabel('Veritabanı kullanıcı adı').fill(credential.user)
  await page.getByLabel('Veritabanı parolası').fill('')
  await page.getByRole('button', { name: 'Kaydet ve doğrula' }).click()
  await expect(page.getByText('Veritabanı parolasını girin.')).toBeVisible()

  const encrypt = page.getByRole('checkbox', { name: 'Bağlantıyı şifrele' })
  if (engine === 'postgresql') await encrypt.uncheck()
  else await encrypt.check()
  await page.getByLabel('Veritabanı parolası').fill('wrong-password-s4')
  await page.getByRole('button', { name: 'Kaydet ve doğrula' }).click()

  if (engine === 'mssql') {
    const trustSummary = page.getByText('Bu sunucunun sertifikasına yine de güven')
    const failedPill = page.getByText('Kimlik doğrulaması başarısız', { exact: true })
    await expect(trustSummary.or(failedPill).first()).toBeVisible({ timeout: 60_000 })
    if (await trustSummary.isVisible()) {
      await waitManualCooldown(active)
      await trustSummary.click()
      await page.getByRole('button', { name: 'Güven ve yeniden dene' }).click()
    }
  }
  await expect(page.getByText('Kimlik doğrulaması başarısız', { exact: true })).toBeVisible({ timeout: 60_000 })
  await expect(page.getByText('Giriş bilgilerini kontrol edip yeniden kaydedin.')).toBeVisible({ timeout: 60_000 })

  await waitManualCooldown(active)
  await openCredentialForm(page)
  await page.getByLabel('Veritabanı kullanıcı adı').fill(credential.user)
  await page.getByLabel('Veritabanı parolası').fill(credential.password)
  if (engine === 'postgresql') await encrypt.uncheck()
  else await encrypt.check()
  await page.getByRole('button', { name: 'Kaydet ve doğrula' }).click()
  await expect(page.getByText('Kimlik doğrulandı')).toBeVisible({ timeout: 60_000 })
  await page.getByRole('searchbox', { name: 'Veritabanı ara' }).fill(database)
  const dbCheckbox = page.getByRole('row', { name: new RegExp(`^${database}\\b`) }).getByRole('checkbox')
  await expect(dbCheckbox).toBeVisible({ timeout: 60_000 })
  await dbCheckbox.check()
  await page.getByRole('button', { name: /Yedekleme işi oluştur/ }).click()

  await expect(page).toHaveURL(/\/backup-jobs\/new/)
  await expect(page.getByText('Seçilen kaynak')).toBeVisible()
  await page.getByLabel('İş adı').fill(name)
  for (let i = 0; i < 8 && !(await page.getByRole('heading', { name: /Adım 4 \/ 4/ }).isVisible()); i++) {
    await page.getByRole('button', { name: 'İleri' }).click()
  }
  await expect(page.getByRole('heading', { name: /Adım 4 \/ 4/ })).toBeVisible({ timeout: 30_000 })
  await page.getByRole('button', { name: 'Kaydet', exact: true }).click()
  await page.getByRole('link', { name, exact: true }).click()
  await page.getByRole('button', { name: 'Şimdi yedekle' }).click()
  await page.getByRole('link', { name: 'Denemeyi aç' }).click()
  await expect(page.getByRole('link', { name: 'Geri yükle', exact: true })).toBeVisible({ timeout: 120_000 })
}

export async function createFileJobViaWizard(page: Page, active: Active, name: string, reference: 's4files' | 's4vss', file: string | readonly string[]) {
  await page.goto(`/tenants/${active.tenantId}/backup-jobs/new`)
  await page.getByRole('radio', { name: /Dosya ve klasörler/ }).check()
  await page.getByLabel('İş adı').fill(name)
  await page.getByRole('combobox', { name: 'Yedekleme bilgisayarı' }).click()
  await page.getByRole('option', { name: new RegExp(active.name) }).click()
  await page.getByRole('combobox', { name: 'Kaynak klasörü' }).click()
  const rootOptions = page.getByRole('option', { name: /s4-source/ })
  await (await rootOptions.count() > 1 ? rootOptions.filter({ hasText: reference }).first() : rootOptions.first()).click()
  await page.getByRole('button', { name: 'Aç: s4-source klasörü' }).click()
  const tree = page.getByRole('tree', { name: 'Dosya ve klasörler' })
  for (const item of typeof file === 'string' ? [file] : file) {
    const row = tree.getByRole('treeitem').filter({ has: page.getByText(item, { exact: true }) })
    await row.locator('input[type="checkbox"]:not([aria-label])').check({ timeout: 60_000 })
  }
  for (let i = 0; i < 8 && !(await page.getByRole('heading', { name: /Adım 4 \/ 4/ }).isVisible()); i++) {
    await page.getByRole('button', { name: 'İleri' }).click()
  }
  await expect(page.getByRole('heading', { name: /Adım 4 \/ 4/ })).toBeVisible({ timeout: 30_000 })
  await page.getByRole('button', { name: 'Kaydet', exact: true }).click()
}

/** Seeds a file job on the S4 file source through the API; `cron` makes it scheduled, otherwise it is manual. */
export async function seedFileJob(active: Active, name: string, path: string, cron?: string): Promise<string> {
  const api = await Api.signIn({ login: active.login, password })
  try {
    const job = await api.call('POST', `/api/tenants/${active.tenantId}/backup-jobs`, {
      name, agentId: active.agentId, overlapPolicy: 'Skip',
      ...(cron ? { plan: { entries: [{ backupType: 'Full', schedule: { enabled: true, cronExpression: cron, timeZone: 'UTC', missedRunGraceSeconds: 1800 } }] } } : {}),
      configuration: { engine: 'file-system', database: 's4files', host: 'localhost', port: null, integratedSecurity: true, databaseCredentialReference: null, encrypt: false, trustServerCertificate: false, stagingReference: 'default', storagePrefix: '', copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred', requiredVerifiedReplicaCount: 1, encryptionPolicy: 'Off', files: { paths: [path], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' }, destinations: [{ storageProvider: 'central', storageConnectionId: null, storageExecutionLocation: 'Backend', isPrimary: true }] },
    }, [200, 201], { 'Idempotency-Key': `s4-${name}` })
    return job.id
  } finally { await api.dispose() }
}

export const sourceDirectory = 'C:\\bp-work\\1161\\s4-source'
export async function writeSourceFile(file: string, content: string) {
  await windows(`[IO.File]::WriteAllText(${quote(`${sourceDirectory}\\${file}`)}, ${quote(content)})`)
}

/** (Re)creates the `s4files` file source on the agent service: an installer replace drops service environment, so enrollment re-adds it. */
export async function configureFileSource() {
  await windows(`
    New-Item -ItemType Directory -Force -Path ${quote(sourceDirectory)} | Out-Null
    $key = 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\BackupAgent'
    $env = @((Get-ItemProperty $key).Environment | Where-Object { $_ -notlike 'Agent__Backup__FileSources__s4files__*' })
    Set-ItemProperty $key Environment ($env + ${quote('Agent__Backup__FileSources__s4files__RootDirectory=' + sourceDirectory)})
    $acl = Get-Acl ${quote(sourceDirectory)}
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule('NT SERVICE\\BackupAgent', 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    Set-Acl ${quote(sourceDirectory)} $acl
    Restart-Service BackupAgent`)
}

/** The installer refuses to replace an agent whose credential store holds anything but identity files; agent logs live there. */
export async function clearAgentLogs() {
  await windows("$s = Get-Service BackupAgent -ErrorAction SilentlyContinue; if ($s) { Stop-Service BackupAgent -Force }; if (Test-Path 'C:\\ProgramData\\BackupAgent\\logs') { Remove-Item 'C:\\ProgramData\\BackupAgent\\logs' -Recurse -Force }")
}
