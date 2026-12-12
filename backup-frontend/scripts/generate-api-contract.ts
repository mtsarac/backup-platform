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
type Schema = { type?: string | string[]; properties?: Record<string, Schema>; required?: string[]; oneOf?: Schema[]; anyOf?: Schema[]; enum?: unknown[]; $ref?: string }
const schemas = spec.components.schemas as Record<string, Schema>
function isNullable(schema: Schema): boolean {
  if (schema.type === 'null' || (Array.isArray(schema.type) && schema.type.includes('null'))) return true
  if (Array.isArray(schema.enum) && schema.enum.includes(null)) return true
  if ((schema.oneOf ?? schema.anyOf)?.some(isNullable)) return true
  if (schema.$ref) { const target = schemas[schema.$ref.split('/').at(-1)!]; return target ? isNullable(target) : false }
  return false
}
function dropNullableRequired(node: unknown): void {
  if (!node || typeof node !== 'object') return
  const schema = node as Schema
  if (schema.properties && schema.required) {
    schema.required = schema.required.filter(name => { const property = schema.properties![name]; return !property || !isNullable(property) })
    if (!schema.required.length) delete schema.required
  }
  for (const value of Object.values(node)) dropNullableRequired(value)
}
function enumIncludesNull(schema: Schema): boolean {
  const target = schema.$ref ? schemas[schema.$ref.split('/').at(-1)!] : schema
  return Boolean(target && Array.isArray(target.enum) && target.enum.includes(null))
}
function dropRedundantNullBranch(node: unknown): void {
  if (!node || typeof node !== 'object') return
  const schema = node as Schema
  for (const key of ['oneOf', 'anyOf'] as const) {
    const branches = schema[key]
    if (!branches) continue
    if (branches.some(branch => branch.type === 'null') && branches.some(branch => branch.type !== 'null' && enumIncludesNull(branch))) {
      schema[key] = branches.filter(branch => branch.type !== 'null')
    }
  }
  for (const value of Object.values(node)) dropRedundantNullBranch(value)
}
dropRedundantNullBranch(schemas)
for (const route of routes) dropRedundantNullBranch(route.schema)
dropNullableRequired(schemas)
for (const route of routes) dropNullableRequired(route.schema)
const out = resolve(here, '../src/lib/api/contract.json')
writeFileSync(out, JSON.stringify({ schemas, routes }))
