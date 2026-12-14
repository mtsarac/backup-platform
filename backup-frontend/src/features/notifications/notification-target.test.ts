import { describe, expect, it } from 'vitest'
import type { InAppNotification } from './types'
import { notificationTarget } from './notification-target'

const item = (type: string): InAppNotification => ({ id: 'n1', eventId: 'e1', type, subjectName: 'Konu', occurredAt: '2026-01-01T00:00:00Z', severity: 'warning', readAt: null } as InAppNotification)

describe('notificationTarget', () => {
  it('sends tenant users to the tenant security settings for security notifications', () => {
    expect(notificationTarget(item('security_suspicious_login'), 'UserAdmin', 'tenant-a')?.href).toBe('/tenants/tenant-a/settings/security')
    expect(notificationTarget(item('security_password_changed'), 'UserAdmin', 'tenant-a')?.href).toBe('/tenants/tenant-a/settings/security')
  })

  it('sends platform-only users to the account area for security notifications', () => {
    expect(notificationTarget(item('security_suspicious_login'), 'PlatformAdmin')?.href).toBe('/account/sessions')
    expect(notificationTarget(item('security_password_changed'), 'PlatformAdmin')?.href).toBe('/account/security')
  })

  it('prefers the notification tenant over the current tenant', () => {
    expect(notificationTarget({ ...item('security_password_changed'), tenantId: 'tenant-b' }, 'UserAdmin', 'tenant-a')?.href).toBe('/tenants/tenant-b/settings/security')
  })
})
