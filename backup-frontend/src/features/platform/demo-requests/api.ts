import { apiRequest } from '@/lib/api/client'
import { query } from '../api'
import type { ListQueryParams, PagedResult } from '../types'
import type { DemoNotificationPreference, DemoRequest } from './types'

const preference = 'demo-requests/notification-preference'

export function getDemoRequests(params: ListQueryParams, signal?: AbortSignal) {
  return apiRequest<PagedResult<DemoRequest>>(`demo-requests${query(params)}`, { signal })
}

export function getDemoNotificationPreference(signal?: AbortSignal) {
  return apiRequest<DemoNotificationPreference>(preference, { signal })
}

export function setDemoNotificationPreference(enabled: boolean) {
  return apiRequest<DemoNotificationPreference>(preference, { method: 'PUT', json: { enabled } })
}
