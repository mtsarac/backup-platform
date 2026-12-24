import type { components } from '@/lib/api/generated'
import type { Complete } from '@/lib/api/request-body'

type Schemas = components['schemas']

export type EmailSecurity = 'starttls' | 'implicit' | 'none'
export type SmsAuthentication = 'none' | 'bearer' | 'basic' | 'header'
export type WebhookAuthentication = 'none' | 'bearer' | 'hmac'

type EmailBody = Schemas['EmailTransportRequest']
export type EmailTransportInput = Omit<Complete<EmailBody>, 'security' | 'username' | 'fromName' | 'version'> & Pick<Required<EmailBody>, 'username' | 'fromName'> & { security: EmailSecurity; version?: string | null }

export type EmailTransport = Omit<Schemas['EmailTransportResponse'], 'security'> & { security: EmailSecurity }

type SmsBody = Schemas['SmsTransportRequest']
export type SmsTransportInput = Omit<Complete<SmsBody>, 'provider' | 'authentication' | 'username' | 'headerName' | 'sender' | 'version'> & Pick<Required<SmsBody>, 'username' | 'headerName' | 'sender'> & { provider: 'generic-http'; authentication: SmsAuthentication; version?: string | null }

export type SmsTransport = Omit<Schemas['SmsTransportResponse'], 'provider' | 'authentication'> & { provider: 'generic-http'; authentication: SmsAuthentication }

export type NotificationTransports = Omit<Schemas['NotificationTransportsResponse'], 'email' | 'sms' | 'webhook'> & { email: EmailTransport; sms?: SmsTransport | null; webhook?: WebhookTransport | null }

type WebhookBody = Schemas['WebhookTransportRequest']
export type WebhookTransportInput = Omit<Complete<WebhookBody>, 'authentication' | 'version'> & { authentication: WebhookAuthentication; version?: string | null }

export type WebhookTransport = Omit<Schemas['WebhookTransportResponse'], 'authentication' | 'version'> & { authentication: WebhookAuthentication; version?: string | null }

export type NotificationTestResult = Schemas['NotificationTestResponse']

export type FailedDelivery = Schemas['FailedDeliveryResponse']
export interface FailedDeliveryQuery { search?: string; channelKind?: string; status?: string; sort?: string; dir?: 'asc' | 'desc'; page?: number; pageSize?: number }
export type NotificationHistoryRetention = Schemas['NotificationHistoryRetentionResponse']
