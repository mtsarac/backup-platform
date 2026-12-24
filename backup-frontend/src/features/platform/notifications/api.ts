import { apiRequest } from '@/lib/api/client'
import { query } from '@/features/platform/api'
import type { PagedResult } from '@/features/platform/types'
import type { EmailTransport, FailedDelivery, FailedDeliveryQuery, EmailTransportInput, NotificationTestResult, NotificationTransports, SmsTransport, SmsTransportInput, WebhookTransport, WebhookTransportInput } from './types'

const base = 'platform/notification-transports'

export function getTransports(signal?: AbortSignal) {
  return apiRequest<NotificationTransports>(base, { signal })
}

export function updateEmailTransport(input: EmailTransportInput) {
  return apiRequest<EmailTransport>(`${base}/email`, { method: 'PUT', json: input })
}

export function setEmailSecret(value: string) {
  return apiRequest<EmailTransport>(`${base}/email/secret`, { method: 'PUT', json: { value } })
}

export function clearEmailSecret() {
  return apiRequest<EmailTransport>(`${base}/email/secret`, { method: 'DELETE' })
}

export function updateSmsTransport(input: SmsTransportInput) {
  return apiRequest<SmsTransport>(`${base}/sms`, { method: 'PUT', json: input })
}

export function setSmsSecret(value: string) {
  return apiRequest<SmsTransport>(`${base}/sms/secret`, { method: 'PUT', json: { value } })
}

export function clearSmsSecret() {
  return apiRequest<SmsTransport>(`${base}/sms/secret`, { method: 'DELETE' })
}

export function updateWebhookTransport(input: WebhookTransportInput) {
  return apiRequest<WebhookTransport>(`${base}/webhook`, { method: 'PUT', json: input })
}

export function setWebhookSecret(value: string) {
  return apiRequest<WebhookTransport>(`${base}/webhook/secret`, { method: 'PUT', json: { value } })
}

export function clearWebhookSecret() {
  return apiRequest<WebhookTransport>(`${base}/webhook/secret`, { method: 'DELETE' })
}

export function testWebhookTransport() {
  return apiRequest<NotificationTestResult>(`${base}/webhook/test`, { method: 'POST' })
}

export function getFailedDeliveries(params: FailedDeliveryQuery, signal?: AbortSignal) {
  return apiRequest<PagedResult<FailedDelivery>>(`platform/notifications/deliveries/failed${query(params)}`, { signal })
}
