import { useEffect, useRef, useState } from 'react'
import { useQuery, type QueryKey } from '@tanstack/react-query'
import { useVisibleTab } from '@/hooks/use-visible-tab'
import { ApiError } from '@/lib/api/client'
import type { DownloadStatus, PreparedDownload } from './types'
import { nativeDownloadUrl } from './native-download-url'

const FINAL: readonly DownloadStatus['state'][] = ['Completed', 'Failed', 'Cancelled']

export type DownloadSession = Omit<PreparedDownload, 'downloadUrl'> & { downloadUrl?: string }

export function safeDownloadUrl(path: string): string | undefined {
  return path.startsWith('/') && !path.startsWith('//') && !/[?#]/.test(path) ? nativeDownloadUrl(path) : undefined
}

export function useDownloadFlow({ active = true, prepare, fetchStatus, statusKey, onPrepared }: {
  active?: boolean
  prepare: () => Promise<PreparedDownload>
  fetchStatus: (sessionId: string, signal: AbortSignal) => Promise<DownloadStatus>
  statusKey: (sessionId: string | undefined) => QueryKey
  onPrepared?: () => void
}) {
  const visible = useVisibleTab()
  const mounted = useRef(true)
  const submitting = useRef(false)
  const link = useRef<string>(undefined)
  const [session, setSession] = useState<DownloadSession>()
  const [unsafe, setUnsafe] = useState(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>()
  useEffect(() => { mounted.current = true; return () => { mounted.current = false } }, [])

  const status = useQuery({
    queryKey: statusKey(session?.sessionId),
    queryFn: ({ signal }) => fetchStatus(session!.sessionId, signal),
    enabled: active && Boolean(session) && !unsafe,
    retry: false,
    refetchInterval: query => visible && !query.state.error && !FINAL.includes(query.state.data?.state ?? 'Preparing') ? 1000 : false,
  })
  const state = status.data?.state
  const forget = () => { link.current = undefined; setSession(current => current && { ...current, downloadUrl: undefined }) }

  useEffect(() => {
    if (!active || !session || session.direct || !link.current || state !== 'Ready') return
    const url = link.current
    const filename = session.filename
    link.current = undefined
    const triggerBrowserDownload = () => {
      const anchor = document.createElement('a')
      anchor.href = url
      anchor.download = filename
      document.body.appendChild(anchor)
      anchor.click()
      anchor.remove()
    }
    if (typeof fetch !== 'function') {
      triggerBrowserDownload()
      return
    }
    const controller = new AbortController()
    void fetch(url, { credentials: 'include', signal: controller.signal })
      .then(async response => {
        if (!response.ok) {
          const payload = await response.json().catch(() => undefined)
          if (mounted.current) {
            setSession(undefined)
            setError(new ApiError(response.status, payload))
          }
          return
        }
        controller.abort()
        if (mounted.current) triggerBrowserDownload()
      })
      .catch(cause => {
        if (cause instanceof DOMException && cause.name === 'AbortError') return
        if (mounted.current) triggerBrowserDownload()
      })
    return () => controller.abort()
  }, [active, session, state])

  async function start() {
    if (submitting.current || !active) return
    submitting.current = true
    link.current = undefined
    setError(undefined); setUnsafe(false); setSession(undefined); setPending(true)
    try {
      const prepared = await prepare()
      onPrepared?.()
      if (!mounted.current) return
      const safe = Boolean(safeDownloadUrl(prepared.downloadUrl))
      setUnsafe(!safe)
      link.current = safe && !prepared.direct ? prepared.downloadUrl : undefined
      setSession({ ...prepared, downloadUrl: safe && prepared.direct ? prepared.downloadUrl : undefined })
    } catch (cause) {
      if (mounted.current) setError(cause)
    } finally {
      submitting.current = false
      if (mounted.current) setPending(false)
    }
  }

  const busy = pending || Boolean(session && !unsafe && !status.error && (state === undefined || !FINAL.includes(state)))
  return { start, forget, busy, pending, session, state, status: status.data, unsafe, error: error ?? status.error }
}

export type DownloadFlow = ReturnType<typeof useDownloadFlow>
