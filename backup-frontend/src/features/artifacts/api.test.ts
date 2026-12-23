import { describe, expect, it, vi } from 'vitest'
import { apiRequest } from '@/lib/api/client'
import { listArtifacts } from './api'

vi.mock('@/lib/api/client', async (original) => ({ ...await original<typeof import('@/lib/api/client')>(), apiRequest: vi.fn() }))

describe('listArtifacts', () => {
  it('bounds picked days in the application zone', async () => {
    await listArtifacts('tenant-a', { from: '2030-01-02', to: '2030-01-03', page: 1, pageSize: 10 }, new AbortController().signal)
    const url = new URL(vi.mocked(apiRequest).mock.calls[0]![0], 'http://localhost')
    expect([url.searchParams.get('from'), url.searchParams.get('to')]).toEqual(['2030-01-01T21:00:00.000Z', '2030-01-03T20:59:59.999Z'])
  })
})
