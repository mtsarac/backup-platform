import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { resetAntiforgery } from '@/lib/api/client'
import { addMembership, addTenantMember, createUser, getAudit, getPlatformAgent, getPlatformAgents, getTenantMemberCandidates, getTenantDeletion, getTenantMembers, getTenants, removeTenantMember, setTenantEnrollment, updateUser } from './api'

let requests: Request[] = []
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

beforeEach(() => {
  requests = []
  resetAntiforgery()
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = new Request(input, init)
    requests.push(request)
    if (new URL(request.url).pathname === '/api/auth/antiforgery') return json({ requestToken: 'token', headerName: 'X-CSRF-TOKEN' })
    return new Response(null, { status: 204 })
  }))
})
afterEach(() => vi.unstubAllGlobals())

const last = () => requests.at(-1)!

describe('platform API paths', () => {
  it('reads an empty answer of the deletion status as no deletion', async () => {
    await expect(getTenantDeletion('tenant-a')).resolves.toBeNull()
  })

  it('sends only non-empty list parameters under /api/platform', async () => {
    await getTenants({ search: 'acme corp', page: 2, pageSize: 25 })
    expect(last().url).toMatch(/\/api\/platform\/tenants\?search=acme\+corp&page=2&pageSize=25$/)
    await getPlatformAgents({ tenantId: '', connectivity: 'online', status: undefined, search: '', page: 1, pageSize: 25 })
    expect(last().url).toMatch(/\/api\/platform\/agents\?connectivity=online&page=1&pageSize=25$/)
    await getAudit({ page: 1 })
    expect(last().url).toMatch(/\/api\/platform\/audit\?page=1$/)
  })

  it('encodes ids and sends the CSRF header on mutations', async () => {
    await getPlatformAgent('tenant/a', 'agent b')
    expect(new URL(last().url).pathname).toBe('/api/platform/tenants/tenant%2Fa/agents/agent%20b')
    await setTenantEnrollment('tenant-a', false)
    expect(last().method).toBe('PUT')
    expect(new URL(last().url).pathname).toBe('/api/platform/tenants/tenant-a/agent-enrollment')
    expect(last().headers.get('X-CSRF-TOKEN')).toBe('token')
    expect(await last().json()).toEqual({ enabled: false })
    await addMembership('tenant-a', 'user-1')
    expect(last().method).toBe('POST')
    expect(await last().json()).toEqual({ userId: 'user-1' })
  })

  it('uses tenant-scoped member paths for workspace members', async () => {
    await getTenantMembers('tenant-a', { page: 1, pageSize: 25 })
    expect(new URL(last().url).pathname).toBe('/api/tenants/tenant-a/members')
    await getTenantMemberCandidates('tenant-a', { search: 'ayse', page: 1, pageSize: 20 })
    expect(new URL(last().url).pathname).toBe('/api/tenants/tenant-a/members/candidates')
    await addTenantMember('tenant/a', 'user-1')
    expect(last().method).toBe('POST')
    expect(new URL(last().url).pathname).toBe('/api/tenants/tenant%2Fa/members')
    expect(await last().json()).toEqual({ userId: 'user-1' })
    await removeTenantMember('tenant-a', 'user/1')
    expect(last().method).toBe('DELETE')
    expect(new URL(last().url).pathname).toBe('/api/tenants/tenant-a/members/user%2F1')
  })

  it('sends account creation and update payloads', async () => {
    const input = { displayName: 'Ada', username: 'ada', email: 'ada@example.com', role: 'UserAdmin' as const }
    await createUser({ ...input, password: 'secret', tenantIds: ['t1', 't2'] })
    expect(new URL(last().url).pathname).toBe('/api/platform/users')
    expect(last().method).toBe('POST')
    expect(await last().json()).toEqual({ ...input, password: 'secret', tenantIds: ['t1', 't2'] })
    await updateUser('user/1', input)
    expect(new URL(last().url).pathname).toBe('/api/platform/users/user%2F1')
    expect(last().method).toBe('PUT')
    expect(await last().json()).toEqual(input)
  })
})
