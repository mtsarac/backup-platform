import { useQueries, useQuery } from '@tanstack/react-query'
import { getAgents } from '@/features/agents/api'
import { agentQueryKeys } from '@/features/agents/hooks'
import { getBackupJobs, getHealthTimeline } from '@/features/backup-jobs/api'
import { backupJobQueryKeys } from '@/features/backup-jobs/hooks'
import { getBackup, getBackups } from '@/features/backups/api'
import { backupQueryKeys } from '@/features/backups/hooks'
import { isActiveRun } from '@/features/backups/presentation'
import { getHealthSummary } from '@/features/dashboard/api'
import { buildRow } from '@/features/dashboard/protection'

const poll = { refetchInterval: 15_000, refetchIntervalInBackground: false } as const
const latestSuccess = { status: 'Succeeded', page: 1, pageSize: 1 } as const

export function useJobRows(tenantId: string) {
  const jobs = useQuery({ queryKey: backupJobQueryKeys.all(tenantId), queryFn: ({ signal }) => getBackupJobs(tenantId, signal), ...poll })
  const agents = useQuery({ queryKey: agentQueryKeys.all(tenantId), queryFn: ({ signal }) => getAgents(tenantId, signal), ...poll })
  const health = useQuery({ queryKey: ['tenant', tenantId, 'observability'], queryFn: ({ signal }) => getHealthSummary(tenantId, signal), ...poll })
  const timeline = useQuery({ queryKey: [...backupJobQueryKeys.all(tenantId), 'health-timeline'], queryFn: ({ signal }) => getHealthTimeline(tenantId, signal), ...poll })
  const jobList = jobs.data
  const successes = useQueries({ queries: (jobList ?? []).map(job => {
    const filters = { ...latestSuccess, jobId: job.id }
    return { queryKey: backupQueryKeys.list(tenantId, filters), queryFn: ({ signal }: { signal: AbortSignal }) => getBackups(tenantId, filters, signal), ...poll }
  }) })
  const activeJobs = (jobList ?? []).filter(job => job.lastRun && isActiveRun(job.lastRun.status))
  const running = useQueries({ queries: activeJobs.map(job => {
    const id = job.lastRun!.id
    return { queryKey: backupQueryKeys.detail(tenantId, id), queryFn: ({ signal }: { signal: AbortSignal }) => getBackup(tenantId, id, signal), ...poll }
  }) })
  const core = [jobs, agents, health, timeline]
  const perJob = [...successes, ...running]
  const rows = (jobList ?? []).map((job, index) => buildRow({
    job,
    health: health.data?.jobs.find(item => item.jobId === job.id),
    days: timeline.data?.jobs.find(item => item.jobId === job.id)?.days ?? [],
    hasSucceeded: (successes[index]?.data?.totalCount ?? 0) > 0,
    lastSuccessId: successes[index]?.data?.items[0]?.id,
    lastSuccessAt: successes[index]?.data?.items[0]?.completedAt,
    skippedFiles: successes[index]?.data?.items[0]?.skippedFiles,
    offline: agents.data?.find(agent => agent.agentId === job.agentId)?.connectivity === 'offline',
    percent: running[activeJobs.indexOf(job)]?.data?.attempts.at(-1)?.progressPercent,
  }))
  return {
    jobList, rows, agents: agents.data, core, perJob,
    error: [...core, ...perJob].find(query => query.error)?.error ?? null,
    isPending: core.some(query => query.isPending) || successes.some(query => query.isPending),
    refetch: () => { for (const query of [...core, ...perJob]) if (query.error) void query.refetch() },
  }
}
