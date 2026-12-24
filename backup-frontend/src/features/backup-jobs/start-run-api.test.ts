import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { startJobRun } from './api'
import { resetAntiforgery } from '@/lib/api/client'

const requests: Request[] = []
beforeEach(() => {
  resetAntiforgery()
  requests.length = 0
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = input instanceof Request ? input : new URL(String(input), 'http://localhost')
    const request = new Request(url, init)
    requests.push(request)
    return new URL(request.url).pathname.endsWith('/auth/antiforgery')
      ? new Response(JSON.stringify({ requestToken: 'csrf-token', headerName: 'X-CSRF-TOKEN' }), { status: 200, headers: { 'Content-Type': 'application/json' } })
      : new Response(null, { status: 204 })
  }))
})
afterEach(() => vi.unstubAllGlobals())

describe('typed run now', () => {
  it('sends backupType in the query string without a request body', async () => {
    await startJobRun('tenant-a', 'job-a', 'key-1', 'Differential')
    const request = requests.find(item => item.url.includes('/backup-jobs/job-a/runs'))!
    expect(request.method).toBe('POST')
    expect(new URL(request.url).pathname).toBe('/api/tenants/tenant-a/backup-jobs/job-a/runs')
    expect(new URL(request.url).searchParams.get('backupType')).toBe('Differential')
    expect(request.headers.get('Idempotency-Key')).toBe('key-1')
    expect(await request.text()).toBe('')
  })
  it('omits the query when no type is given', async () => {
    await startJobRun('tenant-a', 'job-a', 'key-2')
    const request = requests.find(item => item.url.includes('/backup-jobs/job-a/runs'))!
    expect(new URL(request.url).search).toBe('')
    expect(await request.text()).toBe('')
  })
})
