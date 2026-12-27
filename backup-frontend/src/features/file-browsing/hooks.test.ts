import { createElement, type ReactNode } from 'react'
import { act, renderHook, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { createFileBrowseDirectory, getFileBrowse } from './api'
import { FILE_BROWSE_POLL_MS, FILE_BROWSE_TIMEOUT_MS } from './types'
import { pollUntilDone, useCreateFileBrowseDirectory } from './hooks'

const access = vi.hoisted(() => ({ tenantId: 'tenant-a' }))
vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => access }))
vi.mock('./api', () => ({ createFileBrowse: vi.fn(), createFileBrowseDirectory: vi.fn(), getFileBrowse: vi.fn() }))
let cache: QueryClient

function wrapper({ children }: { children: ReactNode }) {
  return createElement(QueryClientProvider, { client: cache }, children)
}

beforeEach(() => {
  vi.clearAllMocks()
  cache = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
})
afterEach(() => { vi.useRealTimers() })

const pending = { id: 'browse-1', status: 'pending' } as never

const input = { reference: 'computer', relativePath: '', name: 'yeni' }

it('times out after 60 seconds and aborts the in-flight poll signal', async () => {
  vi.useFakeTimers()
  expect(FILE_BROWSE_TIMEOUT_MS).toBe(60_000)
  const { promise: aborted, reject } = Promise.withResolvers<never>()
  vi.mocked(getFileBrowse).mockImplementation((_tenantId, _id, signal) => {
    signal?.addEventListener('abort', () => reject(new Error('Aborted')))
    return aborted
  })
  const done = pollUntilDone('tenant-a', pending)
  await vi.advanceTimersByTimeAsync(FILE_BROWSE_TIMEOUT_MS + FILE_BROWSE_POLL_MS)
  await expect(done).resolves.toMatchObject({ status: 'failed', errorCode: 'timeout' })
})

it('stops polling when cancelled', async () => {
  vi.useFakeTimers()
  const controller = new AbortController()
  vi.mocked(getFileBrowse).mockResolvedValue(pending)
  const done = pollUntilDone('tenant-a', pending, controller.signal)
  await vi.advanceTimersByTimeAsync(FILE_BROWSE_POLL_MS * 2)
  expect(getFileBrowse).toHaveBeenCalled()
  controller.abort()
  await expect(done).rejects.toThrow('Aborted')
  expect(vi.mocked(getFileBrowse).mock.calls.at(-1)![2]?.aborted).toBe(true)
})

it('reports a timeout failure for folder creation without invalidating the tree', async () => {
  vi.useFakeTimers()
  const late = Promise.withResolvers<unknown>()
  vi.mocked(createFileBrowseDirectory).mockResolvedValue(pending)
  vi.mocked(getFileBrowse).mockImplementation((_tenantId, _id, signal) => {
    signal?.addEventListener('abort', () => late.reject(new Error('Aborted')), { once: true })
    return late.promise as never
  })
  const invalidate = vi.spyOn(cache, 'invalidateQueries')
  const { result } = renderHook(useCreateFileBrowseDirectory, { wrapper })
  let mutation!: Promise<unknown>
  act(() => { mutation = result.current.mutateAsync(input) })
  await vi.advanceTimersByTimeAsync(FILE_BROWSE_TIMEOUT_MS + FILE_BROWSE_POLL_MS)
  await expect(mutation).resolves.toMatchObject({ status: 'failed', errorCode: 'timeout' })

  expect(invalidate).not.toHaveBeenCalled()
})

it('aborts the in-flight poll when the component unmounts', async () => {
  vi.mocked(createFileBrowseDirectory).mockResolvedValue(pending)
  vi.mocked(getFileBrowse).mockResolvedValue(pending)
  const { result, unmount } = renderHook(useCreateFileBrowseDirectory, { wrapper })
  act(() => { void result.current.mutate(input) })
  await waitFor(() => expect(getFileBrowse).toHaveBeenCalled())
  const signal = vi.mocked(getFileBrowse).mock.calls[0]![2]
  expect(signal?.aborted).toBe(false)
  unmount()
  expect(signal?.aborted).toBe(true)
})
