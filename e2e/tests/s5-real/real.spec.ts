// Real bytes on the isolated bps5 stack: a real Linux agent backs up a file to two MinIO buckets and serves downloads over WebRTC.
import { expect, test, type Page } from '@playwright/test'
import { english, openFileOperations, realWorld, signIn, tenantUrl, watch, type RealWorld } from './support'
import { getObject, objectKey, putObject, removeObject, sha256 } from '../../s3-artifact'

test.skip(process.env.E2E_STATE_FILE !== '.state-s5.json', 'Requires the isolated S5 stack; run e2e/s5-stack.sh and use its documented environment.')
let w: RealWorld
test.beforeAll(async () => { test.setTimeout(180_000); w = await realWorld() })
test.beforeEach(async ({ context }) => {
  await english(context)
  await context.addInitScript(() => {
    const current = window as unknown as {
      __s5SavedFile?: { name: string; chunks: number[][]; closed: boolean }
      showSaveFilePicker?: (opts: { suggestedName: string }) => Promise<unknown>
    }
    current.showSaveFilePicker = async ({ suggestedName }) => {
      const record = { name: suggestedName, chunks: [] as number[][], closed: false }
      current.__s5SavedFile = record
      return {
        async createWritable() {
          return {
            async write(chunk: Uint8Array) { record.chunks.push(Array.from(chunk)) },
            async close() { record.closed = true },
            async abort() { record.chunks.length = 0; record.closed = false },
          }
        },
      }
    }
  })
})

const runUrl = (id: string) => tenantUrl(w.t, `/backup-runs/${id}`)
async function startDownload(page: Page, runId: string) {
  await page.goto(runUrl(runId))
  await openFileOperations(page)
  await page.getByRole('tabpanel', { name: 'Backup actions' }).getByRole('button', { name: 'Download', exact: true }).click()
  await page.getByRole('button', { name: 'Download Backup' }).first().click()
  await page.getByRole('button', { name: 'Save file' }).click()
}
async function savedBytes(page: Page) {
  return await page.evaluate(async () => {
    const current = window as unknown as { __s5SavedFile?: { name: string; chunks: number[][]; closed: boolean } }
    const record = current.__s5SavedFile
    if (!record || !record.closed) return null
    const bytes = new Uint8Array(record.chunks.reduce((sum, chunk) => sum + chunk.length, 0))
    let offset = 0
    for (const chunk of record.chunks) { bytes.set(chunk, offset); offset += chunk.length }
    return { name: record.name, sha256: Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))).map(value => value.toString(16).padStart(2, '0')).join('') }
  })
}

test.describe('download with SHA-256 check', () => {
  test('UserAdmin downloads the real artifact; file bytes hash to the checksum the page shows', async ({ page }) => {
    test.setTimeout(120_000)
    const a = await w.mk()
    const health = watch(page)
    await signIn(page, w.t.account)
    await startDownload(page, a.runId)
    await expect(page.getByRole('button', { name: 'Verified and saved to disk.' })).toBeVisible({ timeout: 90_000 })
    const saved = await savedBytes(page)
    expect(saved).not.toBeNull()
    expect(saved!.name).toMatch(/^backup-[0-9a-f]{32}\.zip$/)
    expect(saved!.sha256).toBe(a.checksum)
    health.expectClean()
  })
})

test.describe('download integrity', () => {
  test('a replica tampered with in storage is not delivered: the download fails and says why', async ({ page }) => {
    test.setTimeout(120_000)
    const a = await w.mk()
    for (const d of w.dests) putObject(d.bucket, objectKey(w.t, d, a.key), Buffer.alloc(getObject(d.bucket, objectKey(w.t, d, a.key)).length, 7))
    await signIn(page, w.t.account)
    await startDownload(page, a.runId)
    await expect(page.getByText('The backup file could not be verified; the download did not complete.', { exact: true })).toBeVisible({ timeout: 90_000 })
    expect(await savedBytes(page)).toBeNull()
  })

  test('with one replica missing the other still serves a bit-identical download', async ({ page }) => {
    test.setTimeout(120_000)
    const a = await w.mk()
    removeObject(w.dests[0].bucket, objectKey(w.t, w.dests[0], a.key))
    await signIn(page, w.t.account)
    await startDownload(page, a.runId)
    await expect(page.getByRole('button', { name: 'Verified and saved to disk.' })).toBeVisible({ timeout: 90_000 })
    const saved = await savedBytes(page)
    expect(saved?.sha256).toBe(a.checksum)
  })

  test('every replica gone: no download starts and the page explains', async ({ page }) => {
    test.setTimeout(120_000)
    const a = await w.mk()
    for (const d of w.dests) removeObject(d.bucket, objectKey(w.t, d, a.key))
    await signIn(page, w.t.account)
    await page.goto(runUrl(a.runId))
    await openFileOperations(page)
    await page.getByRole('tabpanel', { name: 'Backup actions' }).getByRole('button', { name: 'Download', exact: true }).click()
    await page.getByRole('button', { name: 'Download backup' }).click()
    await expect(page.getByText('Download unavailable: no healthy copy can be reached. The replica is currently unavailable for download.', { exact: true })).toBeVisible({ timeout: 90_000 })
    expect(await savedBytes(page)).toBeNull()
  })
})

test.describe('replica repair', () => {
  async function loseReplica(page: Page) {
    const a = await w.mk()
    removeObject(w.dests[1].bucket, objectKey(w.t, w.dests[1], a.key))
    await signIn(page, w.t.account)
    await page.goto(runUrl(a.runId))
    await openFileOperations(page)
    await page.getByRole('tabpanel', { name: 'Backup actions' }).getByRole('button', { name: 'Download', exact: true }).click()
    await page.getByRole('combobox', { name: 'Download target' }).selectOption({ label: `S3 · ${w.dests[1].connectionId}` })
    await page.getByRole('button', { name: 'Download Backup' }).first().click()
    await page.getByRole('button', { name: 'Save file' }).click()
    await expect(page.getByText('The backup file to download was not found in storage.', { exact: true })).toBeVisible({ timeout: 90_000 })
    expect(await savedBytes(page)).toBeNull()
    const deadline = Date.now() + 120_000
    let view = await w.t.tenant.call('GET', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}`)
    while (Date.now() < deadline && !view.replicas.some((r: any) => r.verificationMethod === 'ObjectMissing')) {
      const { promise, resolve } = Promise.withResolvers<void>()
      setTimeout(resolve, 1000)
      await promise
      view = await w.t.tenant.call('GET', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}`)
    }
    expect(view.replicas.map((r: any) => r.verificationMethod).sort()).toEqual(['ObjectMissing', 'ServerSideChecksum'])
    return a
  }

  test('lost copy: run shows partial replication, and the repair button is offered on the artifact', async ({ page }) => {
    test.setTimeout(240_000)
    const a = await loseReplica(page)
    await page.getByRole('button', { name: 'Close' }).click()
    await page.reload()
    await expect(page.getByText('1 copy missing', { exact: true })).toBeVisible({ timeout: 20_000 })
    await page.getByRole('tab', { name: 'Replicas' }).click()
    await page.getByRole('button', { name: 'Repair' }).click()
    await page.getByRole('alertdialog').getByRole('button', { name: 'Start repair' }).click()
    await expect.poll(async () => {
      const repairs = await w.t.tenant.call('GET', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}/repairs`)
      const list = Array.isArray(repairs) ? repairs : repairs.items ?? []
      return list.some((r: any) => r.status === 'Succeeded')
    }, { timeout: 120_000 }).toBe(true)
    await expect(page.getByText('The replica was successfully repaired and verified.')).toBeVisible({ timeout: 60_000 })
    const view = await w.t.tenant.call('GET', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}`)
    const restored = view.replicas.find((r: any) => r.storageConnectionId === w.dests[1].connectionId && r.verificationMethod === 'ServerSideChecksum')
    expect(sha256(getObject(w.dests[1].bucket, objectKey(w.t, w.dests[1], restored.key)))).toBe(a.checksum)
  })

  test('repair started through the API is reflected by the UI once finished: both replicas verified, bytes restored', async ({ page }) => {
    test.setTimeout(240_000)
    const a = await loseReplica(page)
    const op = await w.t.tenant.call('POST', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}/repairs`, { storageProvider: 's3', storageConnectionId: w.dests[1].connectionId }, [200, 201, 202])
    await expect.poll(async () => (await w.t.tenant.call('GET', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}/repairs/${op.id}`)).status, { timeout: 120_000 }).toBe('Succeeded')
    await page.goto(runUrl(a.runId))
    await expect(page.getByText('All copies sound').first()).toBeVisible()
    await page.getByRole('tab', { name: 'Replicas' }).click()
    await expect(page.getByRole('tabpanel').getByText('Verified', { exact: true })).toHaveCount(2)
    const view = await w.t.tenant.call('GET', `/api/tenants/${w.t.tenantId}/backup-artifacts/${a.artifactId}`)
    const restored = view.replicas.find((r: any) => r.storageConnectionId === w.dests[1].connectionId && r.verificationMethod === 'ServerSideChecksum')
    expect(sha256(getObject(w.dests[1].bucket, objectKey(w.t, w.dests[1], restored.key)))).toBe(a.checksum)
  })
})
