import { apiRequest } from '@/lib/api/client'
import type { NotificationHistoryRetention } from './types'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  clearEmailSecret, clearSmsSecret, clearWebhookSecret, getFailedDeliveries, getTransports, setEmailSecret, setSmsSecret, setWebhookSecret, testWebhookTransport, updateEmailTransport, updateSmsTransport, updateWebhookTransport,
} from './api'
import type { ListQueryParams } from '@/features/platform/types'
import type { EmailTransportInput, SmsTransportInput, WebhookTransportInput } from './types'

export const transportKeys = { all: ['platform', 'notification-transports'] as const }
export const failedDeliveryKeys = { all: ['platform', 'failed-notification-deliveries'] as const }

export function useNotificationTransports() {
  return useQuery({ queryKey: transportKeys.all, queryFn: ({ signal }) => getTransports(signal) })
}

function useTransportMutation<V, R>(fn: (variables: V) => Promise<R>, secret = false) {
  const client = useQueryClient()
  return useMutation({
    mutationFn: fn,
    gcTime: secret ? 0 : undefined,
    onSuccess: () => client.invalidateQueries({ queryKey: transportKeys.all }),
  })
}

export const useUpdateEmailTransport = () => useTransportMutation((input: EmailTransportInput) => updateEmailTransport(input))
export const useSetEmailSecret = () => useTransportMutation((value: string) => setEmailSecret(value), true)
export const useClearEmailSecret = () => useTransportMutation(() => clearEmailSecret())
export const useUpdateSmsTransport = () => useTransportMutation((input: SmsTransportInput) => updateSmsTransport(input))
export const useSetSmsSecret = () => useTransportMutation((value: string) => setSmsSecret(value), true)
export const useClearSmsSecret = () => useTransportMutation(() => clearSmsSecret())

export const useUpdateWebhookTransport = () => useTransportMutation((input: WebhookTransportInput) => updateWebhookTransport(input))
export const useSetWebhookSecret = () => useTransportMutation((value: string) => setWebhookSecret(value), true)
export const useClearWebhookSecret = () => useTransportMutation(() => clearWebhookSecret())
export const useTestWebhookTransport = () => useTransportMutation(() => testWebhookTransport())

export function useFailedDeliveries(params: ListQueryParams) {
  return useQuery({ queryKey: [...failedDeliveryKeys.all, params], queryFn: ({ signal }) => getFailedDeliveries(params, signal), placeholderData: keepPreviousData })
}

export const retentionKey = ['platform', 'notification-history-retention'] as const

export function useNotificationHistoryRetention() {
  return useQuery({ queryKey: retentionKey, queryFn: ({ signal }) => apiRequest<NotificationHistoryRetention>('platform/notifications/history-retention', { signal }) })
}
