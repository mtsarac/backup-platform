import { expect, test, type Page } from '@playwright/test'
import { state } from '../../state'
import { english, openFileOperations, signIn, tenantUrl, watch, world, type World } from './support'

let w: World
test.beforeAll(async () => { w = await world() })
test.beforeEach(async ({ context }) => { await english(context) })

const runUrl = (id: string) => tenantUrl(w.populated, `/backup-runs/${id}`)

async function confirmDelete(page: Page) {
  const dialog = page.getByRole('alertdialog')
  const label = await dialog.locator('label').innerText()
  await dialog.getByRole('textbox').fill(label.replace(/^Type the name to confirm:\s*/, '').trim())
  await dialog.getByRole('button', { name: 'Start grace period' }).click()
}

test.describe('artifact detail (inside the run detail)', () => {
  test('shows integrity, restore readiness and retention for a good backup', async ({ page }) => {
    const health = watch(page)
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.view))
    const main = page.getByRole('main')
    await expect(main.getByText('Integrity', { exact: true })).toBeVisible()
    await expect(main.getByText('Intact', { exact: true })).toBeVisible()
    await expect(main.getByRole('link', { name: 'Restore', exact: true })).toHaveAttribute('href', `${runUrl(w.runs.view)}/restore`)
    await openFileOperations(page)
    const retention = page.getByRole('region', { name: 'Retention and deletion' })
    await expect(retention.getByText('Earliest automatic deletion')).toBeVisible()
    await expect(page.getByText(/undefined|NaN|\[object/)).toHaveCount(0)
    health.expectClean()
  })

  test('replication tab lists the destination as verified', async ({ page }) => {
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.view))
    await page.getByRole('tab', { name: 'Replicas' }).click()
    await expect(page.getByRole('tabpanel').getByText('Verified', { exact: true })).toBeVisible()
    await expect(page.getByRole('tabpanel').getByText('All copies sound')).toBeVisible()
  })

  test('UserAdmin sees Download, Share and Delete in the file operations', async ({ page }) => {
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.view))
    await openFileOperations(page)
    for (const name of ['Download', 'Share', 'Delete']) await expect(page.getByRole('tabpanel', { name: 'File operations' }).getByRole('button', { name, exact: true })).toBeVisible()
  })

  test('PlatformAdmin cannot download directly and is told why', async ({ page }) => {
    await signIn(page, state().accounts.platformAdmin)
    await page.goto(runUrl(w.runs.view))
    await openFileOperations(page)
    await expect(page.getByText('Platform administrators cannot download directly', { exact: false })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Download', exact: true })).toHaveCount(0)
  })

  test('delete: dialog explains consequences, Escape leaves the artifact untouched', async ({ page }) => {
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.view))
    await openFileOperations(page)
    await page.getByRole('button', { name: 'Delete', exact: true }).click()
    const dialog = page.getByRole('alertdialog')
    await expect(dialog.getByRole('alert')).toContainText('The other backups cannot be confirmed right now')
    await expect(dialog.getByText('Can it be undone?', { exact: true })).toBeVisible()
    await expect(dialog.getByRole('button', { name: 'Start grace period' })).toBeDisabled()
    await page.keyboard.press('Escape')
    await expect(dialog).toBeHidden()
    const a = await w.populated.tenant.call('GET', `/api/tenants/${w.populated.tenantId}/backup-artifacts/${w.artifacts.view}`)
    expect(a.deleteAfter ?? null).toBeNull()
  })

  test('delete then cancel deletion; state survives a reload', async ({ page }) => {
    const health = watch(page)
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.remove))
    await openFileOperations(page)
    await page.getByRole('button', { name: 'Delete', exact: true }).click()
    await confirmDelete(page)
    await expect(page.getByText('Deletion request received', { exact: false })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Cancel deletion' })).toBeVisible()
    await page.reload()
    await openFileOperations(page)
    await expect(page.getByRole('button', { name: 'Cancel deletion' })).toBeVisible()
    await page.getByRole('button', { name: 'Cancel deletion' }).click()
    await expect(page.getByText('Deletion canceled', { exact: false })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Cancel deletion' })).toHaveCount(0)
    const a = await w.populated.tenant.call('GET', `/api/tenants/${w.populated.tenantId}/backup-artifacts/${w.artifacts.remove}`)
    expect(a.state).toBe('Available')
    health.expectClean()
  })

  test('delete request failing on the server shows the error inside the dialog', async ({ page }) => {
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.share))
    await openFileOperations(page)
    await page.route('**/backup-artifacts/*', (route) => route.request().method() === 'DELETE'
      ? route.fulfill({ status: 500, contentType: 'application/json', body: '{"error":"boom"}' }) : route.continue())
    await page.getByRole('button', { name: 'Delete', exact: true }).click()
    await confirmDelete(page)
    await expect(page.getByRole('alertdialog').getByRole('alert').filter({ hasNotText: /last restorable backup|cannot be confirmed/ })).toBeVisible()
    await expect(page.getByRole('alertdialog')).toBeVisible()
  })

  test('unknown run id shows a not-found state, not a blank page', async ({ page }) => {
    await signIn(page, w.populated.account)
    await page.goto(runUrl('5b0e3c1a-9d3e-4a7b-8f55-2c1d6e9a7b10'))
    await expect(page.getByRole('main').getByText('The record was not found or is not accessible within this workspace.')).toBeVisible()
  })

  test('mobile: run detail has no horizontal overflow', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 740 })
    await signIn(page, w.populated.account)
    await page.goto(runUrl(w.runs.view))
    await expect(page.getByText('Integrity', { exact: true })).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0)
  })
})
