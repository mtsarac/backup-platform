import { useRef } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient, type QueryClient, type UseMutationResult } from '@tanstack/react-query'
import { platformKeys } from '@/features/platform/hooks'
import { storageQueryKeys } from '@/features/storage/hooks'
import { useTenant } from '@/features/tenancy/use-tenant'
import {
  clearPlatformConnectionSecret, clearTenantConnectionSecret, createPlatformConnection, createTenantConnection, deletePlatformConnection,
  deleteTenantConnection, getPlatformConnections, getPlatformProviders, getPlatformTenantConnections, getTenantConnections, getTenantProviders,
  getTenantConnectionCapacity, probeTenantConnectionCapacity,
  setPlatformConnectionEnabled, setPlatformConnectionSecret, setTenantConnectionEnabled, setTenantConnectionSecret, testPlatformConnection,
  testTenantConnection, updatePlatformConnection, updateTenantConnection,
} from './api'
import { getGoogleDriveAuthorizeUrl, disconnectGoogleDrive } from './api'
import type {
  ConnectionTestResponse, ConnectionView, PlatformConnectionFilters, PlatformCreateConnectionInput, PlatformUpdateConnectionInput,
  SecretValues, TenantCreateConnectionInput, TenantUpdateConnectionInput,
} from './types'
import { hasSecretInput } from './descriptor-values'

export const storageConnectionKeys = {
  tenantAll: (tenantId: string) => ['tenant', tenantId, 'storage-connections'] as const,
  tenantList: (tenantId: string) => ['tenant', tenantId, 'storage-connections', 'list'] as const,
  tenantProviders: (tenantId: string) => ['tenant', tenantId, 'storage-connections', 'providers'] as const,
  tenantCapacity: (tenantId: string, id: string) => ['tenant', tenantId, 'storage-connections', id, 'capacity'] as const,
  platformAll: ['platform', 'storage-connections'] as const,
  platformList: (filters: PlatformConnectionFilters) => ['platform', 'storage-connections', 'list', filters] as const,
  platformLists: ['platform', 'storage-connections', 'list'] as const,
  platformTenantList: (tenantId: string) => ['platform', 'storage-connections', 'tenant', tenantId] as const,
  platformTenantLists: ['platform', 'storage-connections', 'tenant'] as const,
  platformProviders: ['platform', 'storage-connections', 'providers'] as const,
}

function invalidateTenantViews(client: QueryClient, tenantId: string) {
  return Promise.all([
    client.invalidateQueries({ queryKey: storageConnectionKeys.tenantList(tenantId) }),
    client.invalidateQueries({ queryKey: storageQueryKeys.quota(tenantId) }),
    client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] }),
  ])
}

function invalidatePlatformViews(client: QueryClient, tenantId: string) {
  return Promise.all([
    client.invalidateQueries({ queryKey: storageConnectionKeys.platformLists }),
    client.invalidateQueries({ queryKey: storageConnectionKeys.platformTenantLists }),
    client.invalidateQueries({ queryKey: platformKeys.storage }),
    client.invalidateQueries({ queryKey: platformKeys.audit }),
    invalidateTenantViews(client, tenantId),
  ])
}

export function useTenantProviders() {
  const { tenantId } = useTenant()
  return useQuery({ queryKey: storageConnectionKeys.tenantProviders(tenantId), queryFn: ({ signal }) => getTenantProviders(tenantId, signal) })
}

export function useTenantConnections() {
  const { tenantId } = useTenant()
  return useQuery({ queryKey: storageConnectionKeys.tenantList(tenantId), queryFn: ({ signal }) => getTenantConnections(tenantId, signal) })
}

export function useTenantConnectionCapacity(connectionId: string, enabled = true) {
  const { tenantId } = useTenant()
  const retainedSince = useRef<number | null>(null)
  return useQuery({
    queryKey: storageConnectionKeys.tenantCapacity(tenantId, connectionId),
    queryFn: ({ signal }) => getTenantConnectionCapacity(tenantId, connectionId, signal),
    enabled: enabled && Boolean(tenantId && connectionId),
    refetchInterval: (query) => {
      const data = query.state.data
      const retained = data?.status === 'Pending' || (data?.status === 'CapacityUnavailable' && Boolean(data.taskId))
      if (!retained) { retainedSince.current = null; return false }
      retainedSince.current ??= Date.now()
      return Date.now() - retainedSince.current < 10 * 60_000 ? 2_000 : false
    },
  })
}

export function useProbeTenantConnectionCapacity(connectionId: string) {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: () => probeTenantConnectionCapacity(tenantId, connectionId),
    onSuccess: (data) => {
      client.setQueryData(storageConnectionKeys.tenantCapacity(tenantId, connectionId), data)
    },
  })
}

export function usePlatformProviders() {
  return useQuery({ queryKey: storageConnectionKeys.platformProviders, queryFn: ({ signal }) => getPlatformProviders(signal) })
}

export function usePlatformConnections(filters: PlatformConnectionFilters) {
  return useQuery({ queryKey: storageConnectionKeys.platformList(filters), queryFn: ({ signal }) => getPlatformConnections(filters, signal), placeholderData: keepPreviousData })
}

export function usePlatformTenantConnections(tenantId: string) {
  return useQuery({ queryKey: storageConnectionKeys.platformTenantList(tenantId), queryFn: ({ signal }) => getPlatformTenantConnections(tenantId, signal), enabled: Boolean(tenantId) })
}

export interface UpdateVariables { connection: ConnectionView; input: PlatformUpdateConnectionInput }
export interface SecretVariables { connection: ConnectionView; values: SecretValues }
export interface EnabledVariables { connection: ConnectionView; enabled: boolean }

export interface ConnectionOps {
  scope: 'tenant' | 'platform'
  update: UseMutationResult<ConnectionView, unknown, UpdateVariables>
  setSecret: UseMutationResult<ConnectionView, unknown, SecretVariables>
  clearSecret: UseMutationResult<ConnectionView, unknown, ConnectionView>
  test: UseMutationResult<ConnectionTestResponse, unknown, ConnectionView>
  setEnabled: UseMutationResult<ConnectionView, unknown, EnabledVariables>
  remove: UseMutationResult<void, unknown, ConnectionView>
}

export function useTenantConnectionOps(): ConnectionOps {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  const onSettled = () => invalidateTenantViews(client, tenantId)
  return {
    scope: 'tenant',
    update: useMutation({ mutationFn: ({ connection, input }: UpdateVariables) => updateTenantConnection(tenantId, connection.id, { name: input.name, configuration: input.configuration }), onSettled }),
    setSecret: useMutation({ mutationFn: ({ connection, values }: SecretVariables) => setTenantConnectionSecret(tenantId, connection.id, values), onSettled, gcTime: 0 }),
    clearSecret: useMutation({ mutationFn: (connection: ConnectionView) => clearTenantConnectionSecret(tenantId, connection.id), onSettled }),
    test: useMutation({ mutationFn: (connection: ConnectionView) => testTenantConnection(tenantId, connection.id), onSettled }),
    setEnabled: useMutation({ mutationFn: ({ connection, enabled }: EnabledVariables) => setTenantConnectionEnabled(tenantId, connection.id, enabled), onSettled }),
    remove: useMutation({ mutationFn: (connection: ConnectionView) => deleteTenantConnection(tenantId, connection.id), onSettled }),
  }
}

export function usePlatformConnectionOps(): ConnectionOps {
  const client = useQueryClient()
  const onSettled = (_data: unknown, _error: unknown, variables: ConnectionView | { connection: ConnectionView }) =>
    invalidatePlatformViews(client, 'connection' in variables ? variables.connection.tenantId : variables.tenantId)
  return {
    scope: 'platform',
    update: useMutation({ mutationFn: ({ connection, input }: UpdateVariables) => updatePlatformConnection(connection.id, input), onSettled }),
    setSecret: useMutation({ mutationFn: ({ connection, values }: SecretVariables) => setPlatformConnectionSecret(connection.id, values), onSettled, gcTime: 0 }),
    clearSecret: useMutation({ mutationFn: (connection: ConnectionView) => clearPlatformConnectionSecret(connection.id), onSettled }),
    test: useMutation({ mutationFn: (connection: ConnectionView) => testPlatformConnection(connection.id), onSettled }),
    setEnabled: useMutation({ mutationFn: ({ connection, enabled }: EnabledVariables) => setPlatformConnectionEnabled(connection.id, enabled), onSettled }),
    remove: useMutation({ mutationFn: (connection: ConnectionView) => deletePlatformConnection(connection.id), onSettled }),
  }
}

export async function saveConnectionDetails(ops: ConnectionOps, connection: ConnectionView, input: TenantUpdateConnectionInput, secret: SecretValues) {
  const updated = await ops.update.mutateAsync({ connection, input })
  return hasSecretInput(secret) ? ops.setSecret.mutateAsync({ connection: updated, values: secret }) : updated
}

export function useCreateTenantConnection() {
  const { tenantId } = useTenant()
  const client = useQueryClient()
  return useMutation({
    mutationFn: (input: TenantCreateConnectionInput) => createTenantConnection(tenantId, input),
    onSettled: () => invalidateTenantViews(client, tenantId),
    gcTime: 0,
  })
}

export function useCreatePlatformConnection() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: ({ tenantId, input }: { tenantId: string; input: PlatformCreateConnectionInput }) => createPlatformConnection(tenantId, input),
    onSettled: (_data, _error, variables) => invalidatePlatformViews(client, variables.tenantId),
    gcTime: 0,
  })
}

export function useGoogleDriveConnect() {
  return useMutation({
    mutationFn: ({ tenantId, connectionId }: { tenantId: string; connectionId: string }) =>
      getGoogleDriveAuthorizeUrl(tenantId, connectionId),
  })
}

export function useGoogleDriveDisconnect() {
  const client = useQueryClient()
  return useMutation({
    mutationFn: ({ tenantId, connectionId }: { tenantId: string; connectionId: string }) =>
      disconnectGoogleDrive(tenantId, connectionId),
    onSettled: (_data, _error, variables) => {
      invalidateTenantViews(client, variables.tenantId)
      invalidatePlatformViews(client, variables.tenantId)
    },
  })
}
