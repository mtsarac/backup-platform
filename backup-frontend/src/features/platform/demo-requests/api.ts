import { apiRequest } from '@/lib/api/client'
import type { DemoNotificationPreference, DemoRequest } from './types'

const preference = 'demo-requests/notification-preference'

export function getDemoRequests(signal?: AbortSignal) {
  return apiRequest<DemoRequest[]>('demo-requests', { signal })
}

export function getDemoNotificationPreference(signal?: AbortSignal) {
  return apiRequest<DemoNotificationPreference>(preference, { signal })
}

export function setDemoNotificationPreference(enabled: boolean) {
  return apiRequest<DemoNotificationPreference>(preference, { method: 'PUT', json: { enabled } })
}
