import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { ListQueryParams } from '../types'
import { getDemoNotificationPreference, getDemoRequests, setDemoNotificationPreference } from './api'

export const demoRequestKeys = {
  list: (params: ListQueryParams) => ['platform', 'demo-requests', 'list', params] as const,
  preference: ['platform', 'demo-requests', 'notification-preference'] as const,
}

export function useDemoRequests(params: ListQueryParams) {
  return useQuery({ queryKey: demoRequestKeys.list(params), queryFn: ({ signal }) => getDemoRequests(params, signal), placeholderData: keepPreviousData })
}

export function useDemoNotificationPreference() {
  return useQuery({ queryKey: demoRequestKeys.preference, queryFn: ({ signal }) => getDemoNotificationPreference(signal) })
}

export function useSetDemoNotificationPreference() {
  const client = useQueryClient()
  return useMutation({ mutationFn: (enabled: boolean) => setDemoNotificationPreference(enabled), onSuccess: (data) => client.setQueryData(demoRequestKeys.preference, data) })
}
