import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { getDemoNotificationPreference, getDemoRequests, setDemoNotificationPreference } from './api'

export const demoRequestKeys = {
  list: ['platform', 'demo-requests'] as const,
  preference: ['platform', 'demo-requests', 'notification-preference'] as const,
}

export function useDemoRequests() {
  return useQuery({ queryKey: demoRequestKeys.list, queryFn: ({ signal }) => getDemoRequests(signal) })
}

export function useDemoNotificationPreference() {
  return useQuery({ queryKey: demoRequestKeys.preference, queryFn: ({ signal }) => getDemoNotificationPreference(signal) })
}

export function useSetDemoNotificationPreference() {
  const client = useQueryClient()
  return useMutation({ mutationFn: (enabled: boolean) => setDemoNotificationPreference(enabled), onSuccess: (data) => client.setQueryData(demoRequestKeys.preference, data) })
}
