import { describe, expect, it } from 'vitest'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { AuditTable } from './audit-table'
import { renderPlatform } from './test-utils'
import type { PlatformAuditEntry } from './types'

const entry = (action: string, index: number, overrides: Partial<PlatformAuditEntry> = {}): PlatformAuditEntry => ({
  id: `audit-${index}`, at: '2026-10-06T08:00:00Z', actorUserId: 'admin-id', actorDisplayName: 'Platform Operatörü', actorKind: 'PlatformAdmin',
  action, tenantId: null, tenantName: null, targetType: 'plan', targetId: 'plan-1', details: {}, ...overrides,
})

async function openDetails() {
  await userEvent.click(screen.getAllByRole('button', { name: /İşlemler/ })[0]!)
  await userEvent.click(await screen.findByRole('menuitem', { name: 'Teknik ayrıntılar' }))
  return screen.findByRole('dialog', { name: 'Teknik ayrıntılar' })
}

describe('audit action labels', () => {
  it.each([
    ['plan.created', 'Plan oluşturuldu'], ['plan.changed', 'Plan değiştirildi'], ['plan.enabled', 'Plan etkinleştirildi'], ['plan.disabled', 'Plan devre dışı bırakıldı'],
    ['subscription.assigned', 'Abonelik atandı'], ['subscription.changed', 'Abonelik planı değiştirildi'], ['subscription.suspended', 'Abonelik askıya alındı'], ['subscription.removed', 'Abonelik kaldırıldı'],
    ['subscription.resumed', 'Abonelik yeniden etkinleştirildi'], ['subscription.storage_limit_override_changed', 'Depolama sınırı için özel değer değiştirildi'],
    ['storage_connection.created', 'Depolama bağlantısı oluşturuldu'], ['storage_connection.updated', 'Depolama bağlantısı güncellendi'],
    ['storage_connection.enabled', 'Depolama bağlantısı etkinleştirildi'], ['storage_connection.disabled', 'Depolama bağlantısı devre dışı bırakıldı'],
    ['storage_connection.deleted', 'Depolama bağlantısı silindi'], ['storage_connection.tested', 'Depolama bağlantısı test edildi'],
    ['storage_connection.secret_rotated', 'Depolama bağlantısı kimlik bilgisi yenilendi'], ['storage_connection.secret_cleared', 'Depolama bağlantısı kimlik bilgisi temizlendi'],
    ['storage_connection.quota_scope_changed', 'Depolama bağlantısının kota kapsamı değiştirildi'],
    ['support.session.opened', 'Destek erişimi başlatıldı'],
  ])('renders %s as readable Turkish and keeps the raw code in technical details', async (action, label) => {
    renderPlatform(<AuditTable exception="activity-feed" rows={[entry(action, 1)]} emptyMessage="yok" />)
    expect(screen.getByText(label)).toBeVisible()
    expect(screen.queryByText(action)).toBeNull()
    const panel = await openDetails()
    expect(within(panel).getByText(action)).toBeVisible()
  })
})

describe('audit log rows', () => {
  it('shows when, what happened, who and which tenant; everything else is collapsed and copyable', async () => {
    const at = new Date(Date.now() - 3 * 3_600_000).toISOString()
    renderPlatform(<AuditTable exception="activity-feed" rows={[entry('membership.role_changed', 1, { at, tenantId: 'tenant-a', tenantName: 'Acme A.Ş.', targetType: 'Membership', targetId: 'user-1', details: { role: 'Admin', changed: true, note: null } })]} emptyMessage="yok" />)
    expect(screen.getByText('3 saat önce')).toBeVisible()
    expect(screen.getByText('Üyelik rolü değiştirildi')).toBeVisible()
    expect(screen.getByText('Platform Operatörü')).toBeVisible()
    expect(screen.getByRole('link', { name: 'Acme A.Ş.' })).toHaveAttribute('href', '/platform/tenants/tenant-a')
    for (const raw of ['membership.role_changed', 'Membership', 'user-1', 'audit-1', 'role', 'Admin', 'PlatformAdmin']) expect(screen.queryByText(raw)).toBeNull()
    const panel = await openDetails()
    expect(within(panel).getByText('membership.role_changed')).toBeVisible()
    expect(within(panel).getByText('Admin')).toBeVisible()
    expect(within(panel).getByRole('button', { name: 'Tümünü kopyala' })).toBeVisible()
  })

  it('says a code it cannot translate is an unknown action instead of printing the code in the body', async () => {
    renderPlatform(<AuditTable exception="activity-feed" rows={[entry('made.up_code', 1)]} emptyMessage="yok" />)
    expect(screen.getByText('Bilinmeyen işlem')).toBeVisible()
    expect(screen.queryByText('made.up_code')).toBeNull()
    const panel = await openDetails()
    expect(within(panel).getByText('made.up_code')).toBeVisible()
  })

  it('shows what a platform admin changed in a tenant without opening technical details', async () => {
    renderPlatform(<AuditTable exception="activity-feed" rows={[entry('tenant.support_request', 1, { targetType: 'http_route', targetId: 'api/tenants/{tenantId:guid}/backup-jobs/{jobId:guid}/runs', details: { method: 'POST' } })]} emptyMessage="yok" />)
    expect(screen.getByText('Destek işlemi')).toBeVisible()
    expect(screen.getByText(/POST backup-jobs\/runs/)).toBeVisible()
    expect(screen.queryByText('tenant.support_request')).toBeNull()
  })

  it('drops the tenant column where the tenant is the page', () => {
    renderPlatform(<AuditTable exception="activity-feed" rows={[entry('plan.created', 1, { tenantId: 'tenant-a', tenantName: 'Acme A.Ş.' })]} showTenant={false} emptyMessage="yok" />)
    expect(screen.queryByRole('link', { name: 'Acme A.Ş.' })).not.toBeInTheDocument()
  })

  it('renders hyphen when tenantId is null and uses a neutral badge for platform admin actors', () => {
    renderPlatform(<AuditTable exception="activity-feed" rows={[entry('plan.created', 1, { tenantId: null, tenantName: null })]} showTenant emptyMessage="yok" />)
    const row = screen.getAllByRole('row')[1]!
    const cells = within(row).getAllByRole('cell')
    expect(cells[3]!).toHaveTextContent('-')
    expect(within(row).getByText('Platform yöneticisi')).not.toHaveClass('text-warning')
    expect(within(row).getByText('Platform yöneticisi')).toHaveClass('bg-secondary')
  })
})
