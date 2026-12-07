import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import type { ListQueryParams } from '@/features/platform/types'
import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export const eventTypes = ['backup_failed', 'backup_stale', 'agent_offline', 'quota_critical', 'replica_degraded', 'storage_capacity_critical', 'backup_size_anomaly'] as const
export const severities = ['info', 'warning', 'critical'] as const
export const channelKinds = ['email', 'webhook', 'sms'] as const
export const visibleChannelKinds = () => channelKinds.filter((kind) => kind !== 'sms' || isFeatureEnabled('sms'))
export const webhookAuthentications = ['none', 'bearer', 'hmac'] as const
export const deliveryStatuses = ['pending', 'in_progress', 'sent', 'failed', 'suppressed', 'cancelled'] as const

export const visibleEventTypes = () => eventTypes.filter((type) => type !== 'backup_size_anomaly' || isFeatureEnabled('sizeAnomaly'))
export type EventType = (typeof eventTypes)[number]
export type Severity = (typeof severities)[number]
export type ChannelKind = (typeof channelKinds)[number]
export type WebhookAuthentication = (typeof webhookAuthentications)[number]
export type DeliveryStatus = (typeof deliveryStatuses)[number]

export type PolicyInput = Schemas['NotificationPolicyRequest']
export type NotificationPolicy = Schemas['NotificationPolicyResponse']
export type ChannelLastDelivery = Schemas['LastDeliveryView']
export type NotificationChannel = Schemas['NotificationChannelView']
export type ChannelList = Schemas['NotificationChannelListResponse']
export type CreateChannelInput = Schemas['CreateNotificationChannelRequest']
export type UpdateChannelInput = Schemas['UpdateNotificationChannelRequest']
export type NotificationDelivery = Schemas['NotificationDeliveryView']
export type ChannelTestResult = Schemas['NotificationTestResponse']
export type InAppNotification = Schemas['InAppNotificationMessage']

export interface DeliveryFilters extends ListQueryParams { status?: DeliveryStatus; kind?: ChannelKind; eventType?: EventType | 'test' }
export type DeliveryPage = Schemas['PagedResultOfNotificationDeliveryView']
