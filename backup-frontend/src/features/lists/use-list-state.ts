import { useUrlParams, oneOf, dayParam, pageParam, LIST_PAGE_SIZE } from './url-params'
import type { SortDirection, SortState } from '@/components/data/data-list'

export type FilterSpec = readonly string[] | 'date' | 'text'
export interface ListConfig<K extends string = string, F extends Record<string, FilterSpec> = Record<string, FilterSpec>> {
  search?: boolean
  filters?: F
  sort: {
    first: Record<K, SortDirection>
    default: { key: K; dir: SortDirection }
  }
  pageSize?: number
  pageKey?: string
  paramPrefix?: string
}
type FilterValues<F> = { [N in keyof F]: F[N] extends readonly (infer V)[] ? V | '' : string }

export interface ListState<K extends string = string, F extends Record<string, FilterSpec> = Record<string, FilterSpec>> {
  search: string
  filters: FilterValues<F>
  sort: { key: K; dir: SortDirection }
  page: number
  pageSize: number
  searchable: boolean
  first: Record<K, SortDirection>
  defaultSort: boolean
  filtering: boolean
  customized: boolean
  setSearch: (value: string) => void
  setFilter: (name: keyof F & string, value: string) => void
  setSort: (key: K, dir: SortDirection) => void
  toggleSort: (key: K) => void
  setPage: (page: number, options?: { replace?: boolean }) => void
  clear: () => void
}

export function parseListState<K extends string, F extends Record<string, FilterSpec>>(get: (name: string) => string, config: ListConfig<K, F>) {
  const filters = Object.fromEntries(Object.entries(config.filters ?? {}).map(([name, spec]) => {
    const value = get(name)
    return [name, spec === 'text' ? value : spec === 'date' ? dayParam(value) : oneOf(value, spec) ?? '']
  })) as FilterValues<F>
  const prefix = config.paramPrefix ?? ''
  const key = oneOf(get(`${prefix}sort`), Object.keys(config.sort.first) as K[])
  const dir = oneOf(get(`${prefix}dir`), ['asc', 'desc'] as const) ?? (key ? config.sort.first[key] : config.sort.default.dir)
  return { search: config.search ? get(`${prefix}search`) : '', filters, sort: { key: key ?? config.sort.default.key, dir } }
}

export function useListState<const F extends Record<string, FilterSpec> = Record<never, FilterSpec>, K extends string = string>(config: ListConfig<K, F>): ListState<K, F> {
  const { get, update: write } = useUrlParams()
  const pageKey = config.pageKey ?? 'page'
  const page = pageParam(get(pageKey))
  const update = (changes: Record<string, string | number>, options?: { replace?: boolean }) => write({ [pageKey]: '', ...changes }, options)
  const { search, filters, sort } = parseListState(get, config)
  const names = Object.keys(config.filters ?? {})
  const isDefault = (key: K, dir: SortDirection) => key === config.sort.default.key && dir === config.sort.default.dir
  const prefix = config.paramPrefix ?? ''
  const setSort = (key: K, dir: SortDirection) => update(isDefault(key, dir) ? { [`${prefix}sort`]: '', [`${prefix}dir`]: '' } : { [`${prefix}sort`]: key, [`${prefix}dir`]: dir })
  return {
    search, filters, sort, page, setSort,
    pageSize: config.pageSize ?? LIST_PAGE_SIZE,
    searchable: Boolean(config.search),
    first: config.sort.first,
    defaultSort: isDefault(sort.key, sort.dir),
    filtering: Boolean(search.trim() || Object.values(filters).some(Boolean)),
    customized: Boolean(search || Object.values(filters).some(Boolean) || !isDefault(sort.key, sort.dir) || page > 1),
    setSearch: value => update({ [`${prefix}search`]: value }, { replace: true }),
    setFilter: (name, value) => update({ [name]: value }),
    toggleSort: key => setSort(key, key === sort.key ? (sort.dir === 'asc' ? 'desc' : 'asc') : config.sort.first[key]),
    setPage: (next, options) => update({ [pageKey]: next === 1 ? '' : next }, options),
    clear: () => update(Object.fromEntries([...(config.search ? [`${prefix}search`] : []), ...names].map(name => [name, '']))),
  }
}

export function sortProps<K extends string>(state: Pick<ListState<K>, 'sort' | 'first' | 'setSort'>): SortState {
  return { key: state.sort.key, direction: state.sort.dir, first: state.first, onChange: (key, dir) => state.setSort(key as K, dir) }
}
