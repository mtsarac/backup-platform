import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useVisibleTab } from '@/hooks/use-visible-tab'
import { useTenant } from '@/features/tenancy/use-tenant'
import { getBackups } from './api'
import { fetchPagePrefix } from './history'
import { isActiveRun } from './presentation'
import type { BackupRun, BackupRunFilters } from './types'
import { getRestores } from '@/features/restores/api'
import { isActiveRestore } from '@/features/restores/presentation'
import type { RestoreFilters, RestoreView } from '@/features/restores/types'

export interface HistoryPageArgs {
  runFilters: BackupRunFilters
  restoreFilters: RestoreFilters
  page: number
  pageSize: number
  includeBackups: boolean
  includeRestores: boolean
  restoreFrom?: string
  restoreTo?: string
  fetchAll?: boolean
  enabled?: boolean
}

export interface HistoryPageData {
  runs: BackupRun[]
  restores: RestoreView[]
  runsTotal: number
  restoresTotal: number
}

export function useHistoryPage({ runFilters, restoreFilters, page, pageSize, includeBackups, includeRestores, restoreFrom, restoreTo, fetchAll = false, enabled = true }: HistoryPageArgs) {
  const { tenantId } = useTenant()
  const visible = useVisibleTab()
  const both = includeBackups && includeRestores
  const need = page * pageSize
  const prefixNeed = fetchAll ? Number.POSITIVE_INFINITY : need
  const dateFiltered = Boolean(restoreFrom || restoreTo)
  return useQuery<HistoryPageData>({
    queryKey: ['tenant', tenantId, 'history', { runFilters, restoreFilters, page, pageSize, includeBackups, includeRestores, restoreFrom, restoreTo, fetchAll }],
    enabled,
    placeholderData: keepPreviousData,
    refetchInterval: (query) => visible && !query.state.error && query.state.data && (query.state.data.runs.some((run) => isActiveRun(run.status)) || query.state.data.restores.some((restore) => isActiveRestore(restore.status))) ? 5000 : false,
    refetchIntervalInBackground: false,
    refetchOnWindowFocus: false,
    queryFn: async ({ signal }) => {
      const runsPromise = !includeBackups
        ? Promise.resolve({ items: [] as BackupRun[], totalCount: 0 })
        : both
          ? fetchPagePrefix((p, s) => getBackups(tenantId, { ...runFilters, page: p, pageSize: s }, signal), prefixNeed)
          : getBackups(tenantId, runFilters, signal).then((result) => ({ items: result.items, totalCount: result.totalCount }))
      const restoresPromise = !includeRestores
        ? Promise.resolve({ items: [] as RestoreView[], totalCount: 0 })
        : (async () => {
            const fetched = dateFiltered
              ? await fetchPagePrefix((p, s) => getRestores(tenantId, { ...restoreFilters, page: p, pageSize: s }, signal), Number.POSITIVE_INFINITY)
              : both
                ? await fetchPagePrefix((p, s) => getRestores(tenantId, { ...restoreFilters, page: p, pageSize: s }, signal), prefixNeed)
                : await getRestores(tenantId, restoreFilters, signal).then((result) => ({ items: result.items, totalCount: result.totalCount }))
            if (!dateFiltered) return fetched
            const items = fetched.items.filter((restore) => (!restoreFrom || restore.createdAt >= restoreFrom) && (!restoreTo || restore.createdAt <= restoreTo))
            return { items, totalCount: items.length }
          })()
      const [runs, restores] = await Promise.all([runsPromise, restoresPromise])
      return { runs: runs.items, restores: restores.items, runsTotal: runs.totalCount, restoresTotal: restores.totalCount }
    },
  })
}
