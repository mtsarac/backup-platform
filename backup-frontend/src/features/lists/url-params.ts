import { useCallback } from 'react'
import { useSearchParams } from 'react-router-dom'

export const LIST_PAGE_SIZE = 25

export const MAX_PAGE = 100_000

export const PAGE_SIZES = [10, 25, 50, 100] as const

export function pageSizeParam(value: string, allowed: readonly number[] = PAGE_SIZES, fallback = LIST_PAGE_SIZE): number {
  const size = Number(value)
  return allowed.includes(size) ? size : fallback
}

export function pageParam(value: string): number {
  const page = Number(value)
  return Number.isInteger(page) && page >= 1 ? Math.min(page, MAX_PAGE) : 1
}

export function useUrlParams() {
  const [params, setParams] = useSearchParams()
  const get = (key: string) => params.get(key) ?? ''
  const update = useCallback((changes: Record<string, string | number | undefined>, options?: { replace?: boolean; state?: unknown }) => {
    setParams((current) => {
      const next = new URLSearchParams(current)
      for (const [key, value] of Object.entries(changes)) {
        if (value === undefined || value === '') next.delete(key)
        else next.set(key, String(value))
      }
      return next
    }, options)
  }, [setParams])
  return { get, update }
}

export function oneOf<T extends string>(value: string, allowed: readonly T[]): T | undefined {
  return allowed.find((item) => item === value)
}

export function dayParam(value: string): string {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return ''
  const date = new Date(value)
  return !Number.isNaN(date.getTime()) && date.toISOString().slice(0, 10) === value ? value : ''
}

export function isCompleteDay(value: string): boolean {
  return dayParam(value) !== '' && value >= '1000-01-01'
}

export const isInvertedRange = (from: string, to: string) => Boolean(from && to && from > to)
