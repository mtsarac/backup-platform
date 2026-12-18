import { useTenantStorageQuota } from '@/features/storage/hooks'

export type PlanAccess =
  | { status: 'loading' }
  | { status: 'error'; error: unknown; retry: () => void }
  | { status: 'missing' }
  | { status: 'ready' }

export function usePlanAccess(): PlanAccess {
  const quota = useTenantStorageQuota()
  if (quota.isPending) return { status: 'loading' }
  if (quota.isError) return { status: 'error', error: quota.error, retry: () => void quota.refetch() }
  if (!quota.data.plan) return { status: 'missing' }
  return { status: 'ready' }
}
