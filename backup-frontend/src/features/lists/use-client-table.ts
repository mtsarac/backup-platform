import { useMemo, useState } from 'react'
import type { SortDirection } from '@/components/data/data-list'

const PAGE_SIZES = [10, 25, 50] as const

export function useClientTable<T, K extends string>({
  rows,
  searchText,
  sortValue,
  first,
  defaultSort,
  filter,
  pageSize: initialPageSize = 10,
}: {
  rows: readonly T[]
  searchText: (row: T) => string
  sortValue: (row: T, key: K) => string | number | null
  first: Record<K, SortDirection>
  defaultSort: { key: K; dir: SortDirection }
  filter?: (row: T) => boolean
  pageSize?: number
}) {
  const [search, setSearchValue] = useState('')
  const [sort, setSortState] = useState(defaultSort)
  const [page, setPage] = useState(1)
  const [pageSize, setPageSizeValue] = useState(initialPageSize)
  const sorted = useMemo(() => {
    const needle = search.trim().toLocaleLowerCase()
    const filtered = rows.filter((row) => (!needle || searchText(row).toLocaleLowerCase().includes(needle)) && (filter?.(row) ?? true))
    return [...filtered].sort((left, right) => {
      const a = sortValue(left, sort.key)
      const b = sortValue(right, sort.key)
      const order = a == null ? 1 : b == null ? -1 : typeof a === 'number' && typeof b === 'number' ? a - b : String(a).localeCompare(String(b))
      return sort.dir === 'asc' ? order : -order
    })
  }, [rows, search, sort, filter, searchText, sortValue])
  const pageCount = Math.max(1, Math.ceil(sorted.length / pageSize))
  const currentPage = Math.min(page, pageCount)
  const setSort = (key: K, dir: SortDirection) => {
    setSortState({ key, dir })
    setPage(1)
  }
  return {
    items: sorted.slice((currentPage - 1) * pageSize, currentPage * pageSize),
    total: sorted.length,
    search,
    setSearch: (value: string) => {
      setSearchValue(value)
      setPage(1)
    },
    sort,
    first,
    setSort,
    toggleSort: (key: K) => setSort(key, sort.key === key ? (sort.dir === 'asc' ? 'desc' : 'asc') : first[key]),
    page: currentPage,
    pageSize,
    pageSizes: PAGE_SIZES,
    setPage,
    setPageSize: (value: number) => {
      setPageSizeValue(value)
      setPage(1)
    },
    filtering: Boolean(search.trim() || filter),
  }
}
