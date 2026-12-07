import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type EmailSecurity = 'starttls' | 'implicit' | 'none'
export type SmsAuthentication = 'none' | 'bearer' | 'basic' | 'header'

export interface EmailTransportInput {
  enabled: boolean
  host: string
  port: number
  security: EmailSecurity
  username: string | null
  fromAddress: string
  fromName: string | null
}

export type EmailTransport = Omit<Schemas['EmailTransportResponse'], 'security'> & { security: EmailSecurity }

export interface SmsTransportInput {
  enabled: boolean
  provider: 'generic-http'
  endpoint: string
  authentication: SmsAuthentication
  username: string | null
  headerName: string | null
  sender: string | null
}

export type SmsTransport = Omit<Schemas['SmsTransportResponse'], 'provider' | 'authentication'> & { provider: 'generic-http'; authentication: SmsAuthentication }

export interface NotificationTransports { email: EmailTransport; sms?: SmsTransport | null }

export type FailedDelivery = Schemas['FailedDeliveryResponse']

export type NotificationHistoryRetention = Schemas['NotificationHistoryRetentionResponse']
