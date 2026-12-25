import { currentLocale, tx } from '@/lib/i18n'
import ky from 'ky'
import type { components } from './generated'
import type { matchesContract as MatchesContract } from './response-validation'
let validatorPromise: Promise<{ matchesContract: typeof MatchesContract }> | undefined
async function matchesContract(method: string, path: string, status: number, body: unknown): Promise<boolean> {
  validatorPromise ??= import('./response-validation')
  return (await validatorPromise).matchesContract(method, path, status, body)
}

export const API_BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? '/api').replace(/\/$/, '')
const http = ky.create({ credentials: 'include', retry: 0, timeout: 30_000, throwHttpErrors: false, headers: { Accept: 'application/json' }, hooks: { beforeRequest: [({ request }) => { request.headers.set('Accept-Language', currentLocale()) }] } })
type ErrorBody = { error?: string; code?: string; reason?: string; message?: string; field?: string; errors?: Record<string, string[]>; activeRunId?: string; sessionId?: string; permission?: string; precheck?: unknown }
export const isNotFound = (error: unknown): error is ApiError => error instanceof ApiError && error.status === 404
export const isForbidden = (error: unknown): error is ApiError => error instanceof ApiError && error.status === 403

export class ApiError extends Error {
  readonly status: number
  readonly retryAfterSeconds?: number
  readonly code?: string
  readonly reason?: string
  readonly field?: string
  readonly backendMessage?: string
  readonly fields: Record<string, string>
  readonly activeRunId?: string
  readonly sessionId?: string
  readonly permission?: string
  readonly precheck?: unknown
  constructor(status: number, body: ErrorBody = {}, retryAfterSeconds?: number) {
    super(tx("API request failed ({0})", { "0": status }))
    this.name = 'ApiError'
    this.status = status
    this.retryAfterSeconds = retryAfterSeconds
    this.code = body.code ?? body.error
    this.reason = body.reason
    this.field = body.field
    this.backendMessage = typeof body.message === 'string' ? body.message : typeof body.error === 'string' && !/^[A-Za-z0-9_.-]{1,80}$/.test(body.error) ? body.error : undefined
    this.activeRunId = body.activeRunId
    this.sessionId = body.sessionId
    this.permission = body.permission
    this.precheck = body.precheck
    this.fields = Object.fromEntries(Object.entries(body.errors ?? {}).map(([field]) => [field, 'invalid_request']))
    if (body.field) this.fields[body.field] = body.code ?? 'invalid_request'
  }
}
let csrf: { requestToken: string; headerName: string } | undefined
let csrfRequest: Promise<typeof csrf> | undefined
let csrfGeneration = 0
const expiredListeners = new Set<() => void>()
export function subscribeSessionExpired(listener: () => void) {
  expiredListeners.add(listener)
  return () => { expiredListeners.delete(listener) }
}
export function resetAntiforgery() {
  csrfGeneration++
  csrf = undefined
  csrfRequest = undefined
}
async function getAntiforgery() {
  if (csrf) return csrf
  if (!csrfRequest) {
    const generation = csrfGeneration
    csrfRequest = (async () => {
      const response = await http(`${API_BASE_URL}/auth/antiforgery`)
      if (!response.ok) throw new ApiError(response.status)
      const token: unknown = await response.json().catch(() => { throw new ApiError(response.status, { code: 'invalid_response' }) })
      if (!await matchesContract('GET', 'auth/antiforgery', response.status, token)) throw new ApiError(response.status, { code: 'invalid_response' })
      if (generation === csrfGeneration) csrf = token as components['schemas']['AntiforgeryTokenResponse']
      return token as components['schemas']['AntiforgeryTokenResponse']
    })().finally(() => { if (generation === csrfGeneration) csrfRequest = undefined })
  }
  return csrfRequest
}
const signInChallengePaths = new Set(['auth/login', 'auth/passkeys/login', 'auth/second-factor/totp', 'auth/second-factor/recovery-code', 'auth/passkeys/second-factor'])
export interface RequestOptions { method?: string; json?: unknown; signal?: AbortSignal; headers?: Record<string, string> }
export async function apiRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  if (path.startsWith('/') || path.includes('://') || path.includes('..')) throw new Error(tx('API path must be relative'))
  const method = (options.method ?? 'GET').toUpperCase()
  const headers = { ...options.headers }
  if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) {
    const token = await getAntiforgery()
    if (!token) throw new Error(tx('Antiforgery token unavailable'))
    headers[token.headerName] = token.requestToken
  }
  const response = await http(`${API_BASE_URL}/${path}`, { ...options, method, headers })
  if (!response.ok) {
    const body: ErrorBody = await response.json<ErrorBody>().catch(() => ({}))
    const retryHeader = response.headers.get('Retry-After')
    const parsedRetry = retryHeader ? Number.parseInt(retryHeader, 10) : NaN
    const retryAfterSeconds = Number.isFinite(parsedRetry) && parsedRetry > 0 ? parsedRetry : undefined
    if (response.status === 401 && !signInChallengePaths.has(path)) {
      resetAntiforgery()
      expiredListeners.forEach(listener => listener())
    }
    throw new ApiError(response.status, body, retryAfterSeconds)
  }
  if (response.status === 204) return undefined as T
  const body: unknown = await response.json().catch(() => { throw new ApiError(response.status, { code: 'invalid_response' }) })
  if (!await matchesContract(method, path, response.status, body)) throw new ApiError(response.status, { code: 'invalid_response' })
  return body as T
}
export function tenantPath(tenantId: string, resource: string) {
  if (!tenantId || /[/?#]/.test(tenantId) || resource.startsWith('/') || resource.includes('..')) throw new Error(tx('Invalid tenant route'))
  return `tenants/${encodeURIComponent(tenantId)}/${resource}`
}
