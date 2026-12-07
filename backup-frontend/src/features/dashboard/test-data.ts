import type { BackupJobHealth } from '@/features/backup-jobs/health'
import type { Dashboard, HealthSummary } from './api'

export const makeDashboard = (patch: Pick<Dashboard, 'artifacts' | 'recentRuns' | 'upcomingJobs'>): Dashboard => ({
  jobs: { total: 0, enabled: 0, scheduled: 0 },
  agents: { total: 0, online: 0, offline: 0, unknown: 0, disabled: 0, revoked: 0 },
  runs: { active: 0, failedLast24Hours: 0, succeededLast24Hours: 0, running: 0, retryPending: 0, cancellationRequested: 0, storageFailedLast24Hours: 0, replicationInsufficientLast24Hours: 0 },
  ...patch,
})

export const makeHealthSummary = (patch: Pick<HealthSummary, 'totalJobs' | 'state'> & { jobs: BackupJobHealth[] }): HealthSummary => ({
  evaluatedAt: '2026-11-18T10:00:00Z', averageScore: null, healthy: 0, degraded: 0, critical: 0,
  capacityRisks: [], recentSizeAnomalies: [], recentSizeAnomaliesTotal: 0,
  ...patch,
})
