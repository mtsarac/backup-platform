import { useState } from 'react'
import type { SortDirection } from '@/components/data/data-list'
import { compareNumber, compareText } from './compare'
import { listRows } from './use-client-list'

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
  const listed = listRows(rows, {
    search,
    searchText,
    matches: filter,
    compare: (left, right) => {
      const a = sortValue(left, sort.key)
      const b = sortValue(right, sort.key)
      return typeof a === 'number' || typeof b === 'number' ? compareNumber(a as number | null, b as number | null) : compareText(a, b)
    },
    dir: sort.dir,
    page,
    pageSize,
  })
  const setSort = (key: K, dir: SortDirection) => {
    setSortState({ key, dir })
    setPage(1)
  }
  return {
    items: listed.rows,
    total: listed.total,
    search,
    setSearch: (value: string) => {
      setSearchValue(value)
      setPage(1)
    },
    sort,
    first,
    setSort,
    toggleSort: (key: K) => setSort(key, sort.key === key ? (sort.dir === 'asc' ? 'desc' : 'asc') : first[key]),
    page: listed.page,
    pageSize,
    pageSizes: [initialPageSize, ...PAGE_SIZES.filter(size => size !== initialPageSize)],
    setPage,
    setPageSize: (value: number) => {
      setPageSizeValue(value)
      setPage(1)
    },
    filtering: Boolean(search.trim() || filter),
  }
}
