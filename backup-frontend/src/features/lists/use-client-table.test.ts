import { describe, expect, it } from 'vitest'
import { act, renderHook } from '@testing-library/react'
import { useClientTable } from './use-client-table'

type Row = { id: string; name: string; count: number }
type Key = 'name' | 'count'

const rows: Row[] = [
  { id: 'a', name: 'alpha', count: 2 },
  { id: 'b', name: 'beta', count: 0 },
  { id: 'c', name: 'gamma', count: 3 },
]

function setup() {
  return renderHook(() => useClientTable<Row, Key>({
    rows,
    searchText: (row) => row.name,
    sortValue: (row, key) => key === 'name' ? row.name : row.count,
    first: { name: 'asc', count: 'desc' },
    defaultSort: { key: 'name', dir: 'asc' },
    filter: (row) => row.count > 0,
    pageSize: 1,
  }))
}

describe('useClientTable', () => {
  it('filters, searches, sorts and pages its rows', () => {
    const { result } = setup()
    expect(result.current.items.map((row) => row.name)).toEqual(['alpha'])
    expect(result.current.total).toBe(2)

    act(() => result.current.setSearch('gam'))
    expect(result.current.items.map((row) => row.name)).toEqual(['gamma'])

    act(() => result.current.setSearch(''))
    act(() => result.current.toggleSort('count'))
    expect(result.current.sort).toEqual({ key: 'count', dir: 'desc' })
    expect(result.current.items.map((row) => row.name)).toEqual(['gamma'])

    act(() => result.current.setPage(2))
    expect(result.current.items.map((row) => row.name)).toEqual(['alpha'])
  })
})

describe('useClientTable matching and ordering', () => {
  const people = [{ name: 'Işık', seen: '2026-10-02' }, { name: 'Çağrı', seen: null }, { name: 'Ali', seen: '2026-10-01' }]
  const table = () => renderHook(() => useClientTable<(typeof people)[number], 'seen'>({
    rows: people,
    searchText: (row) => row.name,
    sortValue: (row) => row.seen,
    first: { seen: 'asc' },
    defaultSort: { key: 'seen', dir: 'asc' },
  }))

  it('folds Turkish letters in search', () => {
    const { result } = table()
    act(() => result.current.setSearch('ISIK'))
    expect(result.current.items.map((row) => row.name)).toEqual(['Işık'])
    act(() => result.current.setSearch('cagri'))
    expect(result.current.items.map((row) => row.name)).toEqual(['Çağrı'])
  })

  it('keeps missing values last in both directions', () => {
    const { result } = table()
    expect(result.current.items.map((row) => row.name)).toEqual(['Ali', 'Işık', 'Çağrı'])
    act(() => result.current.toggleSort('seen'))
    expect(result.current.items.map((row) => row.name)).toEqual(['Işık', 'Ali', 'Çağrı'])
  })
})
