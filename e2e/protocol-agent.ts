// Protocol-only agent for S5: enrolls and plays one agent through the real HTTP agent API, so artifacts, failed runs and offline agents exist without a VM.
// Port of scripts/frontend/quota-smoke-fixture.py. Test DATA only; flows under test still run through the UI.
import { createHash, randomUUID } from 'node:crypto'
import { request, type APIRequestContext } from '@playwright/test'
import { Api, apiUrl, createEnrollmentToken, enableAgentEnrollment, ensureTenant, ensureTenantUser, ensureUnlimitedPlan } from './api'
import type { Account } from './state'

const CAPS = ['file-system.backup.full', 'mssql.backup.full', 'storage.central-upload'].sort()
const LOCAL_VOLUME = '/tmp/e2e-local-disk'

export type ProtocolAgent = { agentId: string; hostName: string; ctx: APIRequestContext; headers: Record<string, string> }
export type S5Tenant = { tenantId: string; tenantName: string; account: Account; tenant: Api; platform: Api }

/** Fresh tenant with one UserAdmin, unlimited plan and enrollment on. `suffix` makes every object name unique to this run. */
export async function seedTenant(platform: Api, suffix: string): Promise<S5Tenant> {
  const tenantName = `e2e-s5-${suffix}`
  const account = { login: `e2e.s5.${suffix}`, password: 'E2e-Passw0rd!2026' }
  const tenantId = await ensureTenant(platform, tenantName)
  await ensureTenantUser(platform, [tenantId], account, { displayName: `S5 ${suffix}` })
  await ensureUnlimitedPlan(platform, tenantId, 'E2E Unlimited')
  await enableAgentEnrollment(platform, tenantId)
  return { tenantId, tenantName, account, tenant: await Api.signIn(account), platform }
}

export async function enrollAgent(t: S5Tenant, hostName: string): Promise<ProtocolAgent> {
  const token = await createEnrollmentToken(t.tenant, t.tenantId)
  const ctx = await request.newContext({ baseURL: apiUrl, ignoreHTTPSErrors: true })
  const r = await ctx.post('/api/agent/enroll', {
    headers: { 'X-Backup-Agent-Protocol': '1.0' },
    data: { enrollmentToken: token, installationId: randomUUID(), agentVersion: '1.2.3', protocolVersion: '1.0', platform: 'linux', hostName, capabilities: CAPS },
  })
  if (r.status() !== 200 && r.status() !== 201) throw new Error(`enroll -> ${r.status()} ${await r.text()}`)
  const e = await r.json()
  const headers = { Authorization: `BackupAgent ${e.credential.credentialId.replaceAll('-', '')}.${e.credential.secret}`, 'X-Backup-Agent-Protocol': '1.0' }
  const canonical = CAPS.map((c) => `${c.length}:${c};9:Supported;0;\n`).join('')
  const caps = await ctx.put('/api/agent/capabilities', {
    headers,
    data: { revision: 'c1-' + createHash('sha256').update(canonical).digest('hex').slice(0, 48), capabilities: CAPS.map((identifier) => ({ identifier, support: 'Supported' })) },
  })
  if (!caps.ok()) throw new Error(`capabilities -> ${caps.status()} ${await caps.text()}`)
  return { agentId: e.agentId, hostName, ctx, headers }
}

export async function heartbeatAgent(agent: ProtocolAgent): Promise<void> {
  const canonical = CAPS.map((c) => `${c.length}:${c};9:Supported;0;\n`).join('')
  const capabilityRevision = 'c1-' + createHash('sha256').update(canonical).digest('hex').slice(0, 48)
  const response = await agent.ctx.post('/api/agent/heartbeat', {
    headers: agent.headers,
    data: { agentVersion: '1.2.3', platform: 'linux', capabilityRevision },
  })
  if (!response.ok()) throw new Error(`heartbeat -> ${response.status()} ${await response.text()}`)
}

export async function createJob(t: S5Tenant, agent: ProtocolAgent, name: string): Promise<string> {
  const { id: storageConnectionId } = await t.tenant.call('POST', `/api/tenants/${t.tenantId}/storage-connections`, {
    providerType: 'local', name, ownership: 'TenantManaged', configuration: { volume: LOCAL_VOLUME, agentId: agent.agentId },
  })
  const job = await t.tenant.call('POST', `/api/tenants/${t.tenantId}/backup-jobs`, {
    name, agentId: agent.agentId, overlapPolicy: 'Queue',
    configuration: { engine: 'mssql', database: 'master', host: 'sql-server', integratedSecurity: true, requiredVerifiedReplicaCount: 1, encryptionPolicy: 'Off', destinations: [{ storageProvider: 'local', storageConnectionId, storageExecutionLocation: 'Backend', isPrimary: true }] },
  }, [200, 201], { 'Idempotency-Key': randomUUID() })
  return job.id
}

const iso = (ms = 0) => new Date(Date.now() + ms).toISOString()

/** Starts a run through the API and plays the agent for it. `failureCode` makes it a failed run; otherwise a Full artifact of `bytes` is recorded. Returns the run id. */
export async function runOnce(t: S5Tenant, agent: ProtocolAgent, jobId: string, opts: { bytes?: number; failureCode?: string } = {}): Promise<string> {
  await t.tenant.call('POST', `/api/tenants/${t.tenantId}/backup-jobs/${jobId}/runs`, {}, [200, 201, 202], { 'Idempotency-Key': randomUUID() })
  const poll = await (await agent.ctx.get('/api/agent/tasks', { headers: agent.headers })).json()
  const backup = poll.tasks?.[0]?.backup
  if (!backup) throw new Error('no pending run for the protocol agent')
  const { attemptId, leaseToken } = backup
  const post = async (path: string, data: unknown) => {
    const r = await agent.ctx.post(`/api/agent/tasks/${attemptId}/${path}`, { headers: agent.headers, data })
    if (!r.ok()) throw new Error(`${path} -> ${r.status()} ${await r.text()}`)
  }
  await post('start', { leaseToken, softwareVersion: '1.2.3', protocolVersion: '1.0', platform: 'linux' })
  if (opts.failureCode) { await post('complete', { leaseToken, status: 'Failed', failureCode: opts.failureCode }); return backup.runId }
  const [{ storageConnectionId, storageTarget }] = backup.configuration.destinations
  const bytes = opts.bytes ?? 1_048_576
  const created = iso()
  const checksum = 'b'.repeat(64)
  const key = `${attemptId.replaceAll('-', '')}/backup.bak`
  await post('complete', {
    leaseToken, status: 'Succeeded',
    destinations: [{ storageProvider: 'local', storageConnectionId, state: 'Verified', upload: 'Succeeded', verification: 'Verified', failureCode: null, key, objectMayRemain: false, startedAt: iso(-4_000), completedAt: iso(-1_000) }],
    artifact: {
      sizeBytes: bytes, sourceChecksum: 'a'.repeat(64), artifactChecksum: checksum, checksumAlgorithm: 'sha256', createdAt: created,
      sourceMetadataJson: JSON.stringify({ engine: 'mssql', databaseName: 'master', backupType: 'Full', backupStartedAt: iso(-10_000), backupFinishedAt: iso(-5_000), backupVerification: { state: 'Passed', method: 'VerifyOnly' } }),
      appliedOptionsJson: JSON.stringify({ copyOnly: true, checksum: true, compression: true }),
      replicas: [{ storageProvider: 'local', storageConnectionId, storageTarget, key, sizeBytes: bytes, checksum, checksumAlgorithm: 'sha256', verificationState: 'Verified', verificationMethod: 'ReadBack', createdAt: created, verifiedAt: created }],
    },
  })
  return backup.runId
}

export function serveFileBrowser(agent: ProtocolAgent, disks: { name: string; path: string }[]) {
  let stopped = false
  let failure: unknown = null
  const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))
  const loop = (async () => {
    while (!stopped) {
      try {
        const poll = await agent.ctx.get('/api/agent/tasks', { headers: agent.headers })
        if (!poll.ok()) throw new Error(`GET /api/agent/tasks -> ${poll.status()}`)
        const body = await poll.json()
        for (const task of body.tasks ?? []) {
          if (task.type !== 'file-browse' || !task.fileBrowse) continue
          const request = task.fileBrowse
          const entries = request.kind === 'roots'
            ? disks.map((disk, index) => ({ name: disk.name, relativePath: `disk-${index + 1}`, isDirectory: true, isSymbolicLink: false, fullPath: disk.path, readyStoragePath: disk.path }))
            : []
          const completed = await agent.ctx.post(`/api/agent/file-browses/${task.id}/complete`, { headers: agent.headers, data: { succeeded: true, errorCode: null, entries, truncated: false } })
          if (!completed.ok()) throw new Error(`POST /api/agent/file-browses/${task.id}/complete -> ${completed.status()}`)
        }
      } catch (caught) { failure = caught; stopped = true }
      for (let waited = 0; waited < 4000 && !stopped; waited += 200) await sleep(200)
    }
  })()
  return async () => {
    stopped = true
    await loop
    if (failure) throw failure
  }
}
