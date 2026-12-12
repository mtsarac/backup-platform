import { readFileSync, writeFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))
const specPath = resolve(here, '../../backup-backend/openapi/BackupPlatform.Api.json')
const spec = JSON.parse(readFileSync(specPath, 'utf8')) as {
  paths: Record<string, Record<string, { responses?: Record<string, { content?: Record<string, { schema?: unknown }> }> }>>
  components: { schemas: Record<string, unknown> }
}
const routes: { method: string; path: string; status: string; schema: unknown }[] = []
for (const [path, operations] of Object.entries(spec.paths)) {
  for (const [method, operation] of Object.entries(operations)) {
    for (const [status, response] of Object.entries(operation.responses ?? {})) {
      if (!status.startsWith('2')) continue
      const content = response.content ?? {}
      const media = content['application/json'] ?? Object.values(content)[0]
      if (!media?.schema) continue
      routes.push({ method: method.toUpperCase(), path: path.startsWith('/api/') ? path.slice(5) : path.replace(/^\//, ''), status, schema: media.schema })
    }
  }
}
const out = resolve(here, '../src/lib/api/contract.json')
writeFileSync(out, JSON.stringify({ schemas: spec.components.schemas, routes }))
