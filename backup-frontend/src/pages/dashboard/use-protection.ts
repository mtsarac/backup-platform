import { useQuery } from '@tanstack/react-query'
import { useJobRows } from '@/features/backup-jobs/use-job-rows'
import { getBackups } from '@/features/backups/api'
import { backupQueryKeys } from '@/features/backups/hooks'
import { getDashboard } from '@/features/dashboard/api'
import { getRestores } from '@/features/restores/api'
import { getTenantStorageQuota } from '@/features/storage/api'
import { storageQueryKeys } from '@/features/storage/hooks'

const poll = { refetchInterval: 15_000, refetchIntervalInBackground: false } as const
const latestSuccess = { status: 'Succeeded', page: 1, pageSize: 1 } as const

export function useProtection(tenantId: string) {
  const base = useJobRows(tenantId)
  const dashboard = useQuery({ queryKey: ['tenant', tenantId, 'dashboard'], queryFn: ({ signal }) => getDashboard(tenantId, signal), ...poll })
  const lastSuccess = useQuery({ queryKey: backupQueryKeys.list(tenantId, latestSuccess), queryFn: ({ signal }) => getBackups(tenantId, latestSuccess, signal), ...poll })
  const quota = useQuery({ queryKey: storageQueryKeys.quota(tenantId), queryFn: ({ signal }) => getTenantStorageQuota(tenantId, signal), ...poll })
  const noLiveJobs = base.jobList?.every(job => job.agentRevoked) ?? false
  const restoreTrial = useQuery({ queryKey: ['tenant', tenantId, 'restores', 'verified'], queryFn: ({ signal }) => getRestores(tenantId, { purpose: 'Verification', status: 'Succeeded', pageSize: 1 }, signal), enabled: noLiveJobs, ...poll })
  const own = [dashboard, lastSuccess]
  const error = base.error ?? own.find(query => query.error)?.error ?? null
  const isPending = base.isPending || own.some(query => query.isPending)
  const rows = base.rows.filter(row => !row.job.agentRevoked)
  const revokedRows = base.rows.filter(row => row.job.agentRevoked)
  return {
    isPending, error, rows, revokedRows, agents: (base.agents ?? []).filter(agent => agent.status !== 'Revoked'), dashboard: dashboard.data, lastSuccess: lastSuccess.data?.items[0], hasSucceededEver: rows.some(row => row.hasSucceeded),
    quota: quota.data, hasRestoreTrial: rows.some(row => row.hasSucceeded) && (restoreTrial.data?.totalCount ?? 0) > 0,
    refetch: () => { base.refetch(); for (const query of own) if (query.error) void query.refetch() },
  }
}
