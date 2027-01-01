import { spawnSync } from 'node:child_process'
import { randomBytes, randomUUID } from 'node:crypto'
import { resolve } from 'node:path'
import { setTimeout as sleep } from 'node:timers/promises'
import { Api, createEnrollmentToken, ensureTenant, ensureTenantUser, ensureUnlimitedPlan } from '../../api'
import { state } from '../../state'
import { createS3Connection, type S3Dest } from '../../s3-artifact'

export { english, openFileOperations, signIn, tenantUrl, watch } from '../s5/support'
export const rand = Math.random().toString(36).slice(2, 7)

export type RealAgent = { agentId: string; hostName: string }
export type RealWorld = { t: { tenantId: string; tenantName: string; account: { login: string; password: string }; tenant: Api; platform: Api }; agent: RealAgent; dests: [S3Dest, S3Dest]; jobId: string; mk: () => Promise<{ runId: string; artifactId: string; checksum: string; key: string; payload: Buffer }> }

const project = process.env.COMPOSE_PROJECT_NAME
const repoRoot = resolve(import.meta.dirname, '../../..')
const composeFiles = ['-f', resolve(repoRoot, 'docker-compose.yml'), '-f', resolve(repoRoot, 'e2e/compose/docker-compose.e2e-s5.yml'), '-f', resolve(repoRoot, 'e2e/compose/docker-compose.e2e-storage.yml')]

function docker(args: string[], input?: Buffer, extraEnv: Record<string, string> = {}) {
  const result = spawnSync('docker', args, { input, env: { ...process.env, ...extraEnv }, maxBuffer: 64 << 20 })
  if (result.status !== 0) throw new Error(`docker ${args.join(' ')} -> ${result.status}: ${result.stderr?.toString()}`)
  return result.stdout
}

let cached: Promise<RealWorld> | undefined

export function realWorld(): Promise<RealWorld> {
  cached ??= (async () => {
    if (!project) throw new Error('COMPOSE_PROJECT_NAME is required for the real S5 agent')
    const platform = await Api.signIn(state().accounts.platformAdmin)
    const tenantName = `e2e-s5-${rand}r`
    const account = { login: `e2e.s5.${rand}r`, password: 'E2e-Passw0rd!2026' }
    const tenantId = await ensureTenant(platform, tenantName)
    await ensureTenantUser(platform, [tenantId], account, { displayName: `S5 ${rand}r` })
    await ensureUnlimitedPlan(platform, tenantId, 'E2E Unlimited')
    const tenant = await Api.signIn(account)
    const token = await createEnrollmentToken(tenant, tenantId)
    const hostName = `s5-real-${rand}`
    const deadline = Date.now() + 90_000
    let agentId = ''
    docker(['compose', '-p', project, ...composeFiles, '--profile', 'agent', 'up', '-d', '--force-recreate', '--no-deps', 's5-agent', 'sftp-proof', 'samba-proof'],
        undefined, { S5_AGENT_TOKEN: token, S5_AGENT_NAME: hostName })
    while (Date.now() < deadline) {
      const agents = await tenant.call('GET', `/api/tenants/${tenantId}/agents`)
      const list = Array.isArray(agents) ? agents : agents.items ?? []
      const found = list.find((item: any) => item.hostName === hostName && item.connectivity === 'online')
      if (found) { agentId = found.agentId; break }
      await sleep(1000)
    }
    if (!agentId) throw new Error(`Real S5 agent ${hostName} did not come online`)
    const agent: RealAgent = { agentId, hostName }
    const t = { tenantId, tenantName, account, tenant, platform }
    const dests: [S3Dest, S3Dest] = [await createS3Connection(t, `s5-a-${rand}`, `e2e-s5-a-${rand}`), await createS3Connection(t, `s5-b-${rand}`, `e2e-s5-b-${rand}`)]
    const job = await tenant.call('POST', `/api/tenants/${tenantId}/backup-jobs`, {
      name: `s5-real-job-${rand}`, agentId, overlapPolicy: 'Queue',
      configuration: {
        engine: 'file-system', database: 's5', host: 'localhost', port: null, integratedSecurity: true,
        databaseCredentialReference: null, encrypt: false, trustServerCertificate: false, stagingReference: 'default',
        storagePrefix: '', copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred',
        requiredVerifiedReplicaCount: 2, encryptionPolicy: 'Off',
        files: { paths: ['s5-real-payload.bin'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' },
        destinations: dests.map((d, i) => ({ storageProvider: 's3', storageConnectionId: d.connectionId, storageExecutionLocation: 'Backend', isPrimary: i === 0 })),
      },
    }, [200, 201], { 'Idempotency-Key': randomUUID() })
    const jobId = job.id as string
    const mk = async () => {
      const payload = randomBytes(2_097_152)
      docker(['exec', '-i', `${project}-s5-agent`, 'tee', '/var/lib/s5-agent/data/s5-real-payload.bin'], payload)
      const started = await tenant.call('POST', `/api/tenants/${tenantId}/backup-jobs/${jobId}/runs`, {}, [200, 201, 202], { 'Idempotency-Key': randomUUID() })
      const runDeadline = Date.now() + 120_000
      while (Date.now() < runDeadline) {
        const run = await tenant.call('GET', `/api/tenants/${tenantId}/backup-runs/${started.id}`)
        if (run.status === 'Succeeded') {
          const artifact = run.attempts.flatMap((a: any) => a.artifacts).at(-1)
          const view = await tenant.call('GET', `/api/tenants/${tenantId}/backup-artifacts/${artifact.id}`)
          return { runId: run.id as string, artifactId: artifact.id as string, checksum: view.sourceChecksum as string, key: view.replicas[0].key as string, payload }
        }
        if (['Failed', 'Cancelled', 'AgentLost'].includes(run.status)) throw new Error(`Real S5 run ${started.id} ended ${run.status}: ${run.reasonCode}`)
        await sleep(1500)
      }
      throw new Error(`Real S5 run ${started.id} timed out`)
    }
    return { t, agent, dests, jobId, mk }
  })()
  return cached
}
