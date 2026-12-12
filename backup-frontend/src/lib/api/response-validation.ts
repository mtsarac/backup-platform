import contract from './contract.json'

interface Route { method: string; path: string; status: string; schema: Schema }
interface Schema {
  type?: string | string[]
  properties?: Record<string, Schema>
  required?: string[]
  items?: Schema
  additionalProperties?: Schema | boolean
  enum?: unknown[]
  oneOf?: Schema[]
  anyOf?: Schema[]
  allOf?: Schema[]
  pattern?: string
  $ref?: string
}
const schemas = contract.schemas as Record<string, Schema>
const routes = contract.routes as Route[]
const segmentsOf = (path: string) => (path.split('?')[0]!).split('/').filter(Boolean)

function matchesType(type: string, value: unknown): boolean {
  switch (type) {
    case 'null': return value === null
    case 'string': return typeof value === 'string'
    case 'boolean': return typeof value === 'boolean'
    case 'number': return typeof value === 'number'
    case 'integer': return typeof value === 'number' && Number.isInteger(value)
    case 'array': return Array.isArray(value)
    case 'object': return typeof value === 'object' && value !== null && !Array.isArray(value)
    default: return true
  }
}

function validate(schema: Schema, value: unknown): boolean {
  if (schema.$ref) {
    const target = schemas[schema.$ref.split('/').at(-1)!]
    return target ? validate(target, value) : true
  }
  if (schema.enum && !schema.enum.some(candidate => candidate === value)) return false
  if (schema.oneOf && schema.oneOf.filter(candidate => validate(candidate, value)).length !== 1) return false
  if (schema.anyOf && !schema.anyOf.some(candidate => validate(candidate, value))) return false
  if (schema.allOf && !schema.allOf.every(candidate => validate(candidate, value))) return false
  if (schema.type) {
    const types = Array.isArray(schema.type) ? schema.type : [schema.type]
    if (!types.some(type => matchesType(type, value))) return false
  }
  if (schema.pattern && typeof value === 'string' && !new RegExp(schema.pattern).test(value)) return false
  if (typeof value === 'object' && value !== null && !Array.isArray(value)) {
    const object = value as Record<string, unknown>
    if (schema.required && !schema.required.every(key => key in object)) return false
    if (schema.properties) {
      for (const [key, property] of Object.entries(schema.properties)) {
        if (key in object && !validate(property, object[key])) return false
      }
    }
    if (schema.additionalProperties && typeof schema.additionalProperties === 'object') {
      const known = schema.properties ? Object.keys(schema.properties) : []
      for (const [key, entry] of Object.entries(object)) {
        if (!known.includes(key) && !validate(schema.additionalProperties, entry)) return false
      }
    }
  }
  if (Array.isArray(value) && schema.items && !value.every(item => validate(schema.items!, item))) return false
  return true
}

export function matchesContract(method: string, path: string, status: number, body: unknown): boolean {
  const wanted = segmentsOf(path)
  const route = routes.find(candidate => {
    if (candidate.method !== method.toUpperCase() || candidate.status !== String(status)) return false
    const segments = segmentsOf(candidate.path)
    return segments.length === wanted.length && segments.every((segment, index) => segment.startsWith('{') || segment === wanted[index])
  })
  if (!route) return true
  try { return validate(route.schema, body) } catch { return false }
}
