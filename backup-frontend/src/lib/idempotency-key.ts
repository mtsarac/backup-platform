import { useMemo, useRef } from 'react'
import { sha256 } from '@noble/hashes/sha2.js'
import { bytesToHex, utf8ToBytes } from '@noble/hashes/utils.js'
import { ApiError } from '@/lib/api/client'

export const isUncertainError = (error: unknown) => error != null && (!(error instanceof ApiError) || error.status >= 500)

export function useIdempotencyKey() {
  const slot = useRef<{ body: string; key: string } | null>(null)
  return useMemo(() => ({
    keyFor(body: unknown) {
      const serialized = JSON.stringify(body)
      if (slot.current?.body !== serialized) slot.current = { body: serialized, key: crypto.randomUUID() }
      return slot.current.key
    },
    settle(error?: unknown) {
      if (!isUncertainError(error)) slot.current = null
    },
    reset() {
      slot.current = null
    },
  }), [])
}

const PREFIX = 'bp_idem:'
const digest = (body: string) => PREFIX + bytesToHex(sha256(utf8ToBytes(body)))

export const pendingKeys = {
  take(body: string) {
    try {
      const id = digest(body)
      const key = sessionStorage.getItem(id) ?? crypto.randomUUID()
      sessionStorage.setItem(id, key)
      return key
    } catch { return crypto.randomUUID() }
  },
  drop(body: string) {
    try { sessionStorage.removeItem(digest(body)) } catch {}
  },
  clear() {
    try {
      Object.keys(sessionStorage).filter(name => name.startsWith(PREFIX)).forEach(name => sessionStorage.removeItem(name))
    } catch {}
  },
}
