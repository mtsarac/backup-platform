import type { ListQueryParams } from '@/features/platform/types'
import type { FilterSpec, ListState } from './use-list-state'

export type ServerListQuery<F extends Record<string, FilterSpec> = Record<string, FilterSpec>> =
  ListQueryParams & { page: number; pageSize: number } & { [N in keyof F]?: F[N] extends readonly (infer V)[] ? V : string }

export function toServerQuery<K extends string, F extends Record<string, FilterSpec>>(state: ListState<K, F>): ServerListQuery<F> {
  const search = state.search.trim()
  return {
    page: state.page, pageSize: state.pageSize,
    ...(search && { search }),
    ...(!state.defaultSort && { sort: state.sort.key, dir: state.sort.dir }),
    ...Object.fromEntries(Object.entries(state.filters).filter(([, value]) => value)),
  } as ServerListQuery<F>
}
