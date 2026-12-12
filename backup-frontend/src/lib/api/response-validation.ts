import Ajv, { type ValidateFunction } from 'ajv'
import addFormats from 'ajv-formats'
import contract from './contract.json'

interface Route { method: string; path: string; status: string; schema: Record<string, unknown> }
const schemas = contract.schemas as Record<string, unknown>
const routes = contract.routes as Route[]
const ajv = addFormats(new Ajv({ strict: false, allErrors: false }))
const compiled = new Map<string, ValidateFunction>()
const segmentsOf = (path: string) => (path.split('?')[0]!).split('/').filter(Boolean)

function validatorFor(route: Route): ValidateFunction {
  const key = `${route.method} ${route.path} ${route.status}`
  let validator = compiled.get(key)
  if (!validator) {
    validator = ajv.compile({ ...route.schema, components: { schemas } })
    compiled.set(key, validator)
  }
  return validator
}

export function matchesContract(method: string, path: string, status: number, body: unknown): boolean {
  const wanted = segmentsOf(path)
  const route = routes.find(candidate => {
    if (candidate.method !== method.toUpperCase() || candidate.status !== String(status)) return false
    const segments = segmentsOf(candidate.path)
    return segments.length === wanted.length && segments.every((segment, index) => segment.startsWith('{') || segment === wanted[index])
  })
  if (!route) return true
  try { return validatorFor(route)(body) } catch { return false }
}
