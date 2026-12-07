import { apiRequest, tenantPath } from '@/lib/api/client'
import type { components } from '@/lib/api/generated'
import type { BackupJob } from '@/features/backup-jobs/types'
import type { BackupRun } from '@/features/backups/types'

export type Dashboard = Omit<components['schemas']['DashboardResponse'], 'recentRuns' | 'upcomingJobs'> & { recentRuns: BackupRun[]; upcomingJobs: BackupJob[] }
export type HealthSummary = components['schemas']['BackupHealthSummary']

export const getDashboard = (tenantId: string, signal?: AbortSignal) => apiRequest<Dashboard>(tenantPath(tenantId, 'dashboard'), { signal })
export const getHealthSummary = (tenantId: string, signal?: AbortSignal) => apiRequest<HealthSummary>(tenantPath(tenantId, 'observability/health-summary'), { signal })
