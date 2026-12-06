import { foldSearch } from './fold-search'
import type { ListState, FilterSpec } from './use-list-state'

interface ClientListOptions<T, K extends string, F extends Record<string, FilterSpec>> {
  searchText?: (row: T) => string
  filters?: { [N in keyof F]?: (row: T, value: string) => boolean }
  comparators: Record<K, (a: T, b: T) => number>
  tieBreak?: (a: T, b: T) => number
  pageSize?: number
}

export function useClientList<T, K extends string, F extends Record<string, FilterSpec>>(rows: readonly T[], state: ListState<K, F>, options: ClientListOptions<T, K, F>) {
  const needle = foldSearch(state.search.trim())
  const active = Object.entries(state.filters).filter(([, value]) => value) as [keyof F & string, string][]
  const compare = options.comparators[state.sort.key]
  const matching = rows.filter(row => (!needle || foldSearch(options.searchText?.(row) ?? '').includes(needle))
    && active.every(([name, value]) => options.filters?.[name]?.(row, value) ?? true))
  const sorted = matching.toSorted((a, b) => { const order = compare(a, b); return (state.sort.dir === 'asc' || !Number.isFinite(order) ? order : -order) || (options.tieBreak?.(a, b) ?? 0) })
  const { pageSize } = options
  const pageCount = pageSize ? Math.max(1, Math.ceil(sorted.length / pageSize)) : 1
  const page = Math.min(state.page, pageCount)
  return { rows: pageSize ? sorted.slice((page - 1) * pageSize, page * pageSize) : sorted, total: sorted.length, page, pageCount }
}
