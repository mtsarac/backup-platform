import { useContext, useEffect, useState, type ReactNode } from 'react'
import { HubConnectionBuilder } from '@microsoft/signalr'
import { QueryClientContext, useMutation, useQuery, type QueryClient } from '@tanstack/react-query'
import { AlertTriangle, Bell, Check, Info, Server, Share2, ShieldAlert, type LucideIcon } from 'lucide-react'
import { Link, useInRouterContext } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Badge } from '@/components/ui/badge'
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover'
import { StableText } from '@/components/ui/stable-text'
import { ErrorNotice } from '@/components/ui/notice'
import { EmptyState } from '@/components/ui/empty-state'
import { Skeleton } from '@/components/ui/skeleton'
import { AuthContext } from '@/features/auth/auth-context'
import type { AccountSession } from '@/features/auth/types'
import { TenantContext } from '@/features/tenancy/tenant-context'
import { API_BASE_URL, apiRequest } from '@/lib/api/client'
import { formatDateTime, formatRelativeTime } from '@/lib/format'
import type { InAppNotification } from './types'
import { tx, useLanguage } from '@/lib/i18n'
import { cn } from '@/lib/utils'
import { eventTypeLabels, shareEventTypes } from './labels'
import { NotificationDetailPanel } from './notification-panel'
import { desktopException } from '@/lib/desktop-only'
import { notificationTarget } from './notification-target'
import { useLargeScreen } from '@/hooks/use-large-screen'

type Tone = 'error' | 'warning' | 'neutral'
const failureTypes = new Set(['backup_failed', 'agent_offline', 'quota_critical', 'storage_capacity_critical', 'replica_degraded'])
const warningTypes = new Set(['backup_stale', 'backup_size_anomaly', 'backup_deletion_warning'])

function describeType(type: string): { tone: Tone; Icon: LucideIcon } {
  if (type.startsWith('security_')) return { tone: 'warning', Icon: ShieldAlert }
  if (failureTypes.has(type)) return { tone: 'error', Icon: type === 'agent_offline' ? Server : AlertTriangle }
  if (warningTypes.has(type)) return { tone: 'warning', Icon: AlertTriangle }
  if (shareEventTypes[type]) return { tone: 'neutral', Icon: Share2 }
  return { tone: 'neutral', Icon: Info }
}
const toneClass: Record<Tone, string> = { error: 'bg-error-subtle text-error', warning: 'bg-warning-subtle text-warning', neutral: 'bg-neutral-subtle text-neutral' }

export function InAppNotifications({ userId }: { userId: string }) {
  const client = useContext(QueryClientContext)
  if (!client) return null
  return <InAppNotificationsConnected userId={userId} client={client} />
}

function InAppNotificationsConnected({ userId, client }: { userId: string; client: QueryClient }) {
  useLanguage()
  const large = useLargeScreen()
  const auth = useContext(AuthContext)
  const tenant = useContext(TenantContext)
  const inRouter = useInRouterContext()
  const [open, setOpen] = useState(false)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [confirmItem, setConfirmItem] = useState<InAppNotification | null>(null)
  const key = ['in-app-notifications', userId] as const
  const list = useQuery({ queryKey: key, queryFn: ({ signal }) => apiRequest<InAppNotification[]>('notifications/in-app', { signal }) })
  const readNotifications = (ids: string[]) => Promise.all(ids.map((id) => apiRequest<void>(`notifications/in-app/${encodeURIComponent(id)}/read`, { method: 'POST' })))
  const markRead = useMutation({
    mutationFn: readNotifications,
    onSettled: () => client.invalidateQueries({ queryKey: key }),
  })
  const markReadOnOpen = useMutation({
    mutationFn: readNotifications,
    meta: desktopException,
    onSettled: () => client.invalidateQueries({ queryKey: key }),
  })

  const confirmSessionId = confirmItem?.type === 'security_suspicious_login' ? confirmItem.facts?.sessionId : undefined
  const sessions = useQuery({ queryKey: ['auth', 'sessions'], queryFn: ({ signal }) => apiRequest<AccountSession[]>('auth/sessions', { signal }), enabled: Boolean(confirmSessionId) })
  const confirmSession = confirmSessionId ? sessions.data?.find((session) => session.id === confirmSessionId) : undefined
  const signOut = useMutation({
    mutationFn: () => apiRequest<void>(`auth/sessions/${encodeURIComponent(confirmSessionId ?? '')}`, { method: 'DELETE' }),
    meta: desktopException,
    onSuccess: async () => {
      if (confirmSession?.isCurrent) { setConfirmItem(null); await auth?.clearAuth(); return }
      await client.invalidateQueries({ queryKey: ['auth', 'sessions'] })
      setConfirmItem(null)
    },
  })

  useEffect(() => {
    let stopped = false
    let retry: number | undefined
    const hubUrl = new URL('/hubs/notifications', new URL(API_BASE_URL, window.location.origin)).toString()
    const connection = new HubConnectionBuilder().withUrl(hubUrl, { withCredentials: true }).withAutomaticReconnect().build()
    const reload = () => { void client.invalidateQueries({ queryKey: ['in-app-notifications', userId] }) }
    connection.on('notificationReceived', (notification: InAppNotification) => {
      client.setQueryData<InAppNotification[]>(['in-app-notifications', userId], (current) => {
        if (!current) return current
        const existing = current.find((item) => item.id === notification.id)
        return [existing ? { ...notification, readAt: existing.readAt ?? notification.readAt, recognizedAt: existing.recognizedAt ?? notification.recognizedAt } : notification, ...current.filter((item) => item.id !== notification.id)]
      })
      reload()
    })
    connection.onreconnected(reload)
    const start = () => {
      void connection.start().then(() => { if (!stopped) reload() }).catch(() => {
        if (!stopped) retry = window.setTimeout(start, 5000)
      })
    }
    connection.onclose(() => { if (!stopped) retry = window.setTimeout(start, 5000) })
    start()
    return () => { stopped = true; clearTimeout(retry); void connection.stop() }
  }, [client, userId])

  const items = [...(list.data ?? [])].sort((a, b) => (Date.parse(b.occurredAt) - Date.parse(a.occurredAt)) || 0)
  const unreadItems = items.filter((item) => !item.readAt)
  const unread = unreadItems.length
  const role = auth?.user?.role
  const settingsHref = role === 'PlatformAdmin' ? '/platform/notification-transports' : tenant?.tenantId ? `/tenants/${encodeURIComponent(tenant.tenantId)}/settings` : null
  const openLink = (href: string, className: string, children: ReactNode, onClick?: () => void) => inRouter
    ? <Link className={className} to={href} onClick={onClick}>{children}</Link>
    : <a className={className} href={href} onClick={onClick}>{children}</a>

  const row = (item: InAppNotification) => {
    const { tone, Icon } = describeType(item.type)
    const security = item.type.startsWith('security_')
    const title = security ? tx('Hesap güvenliği') : item.subjectName
    const isUnread = !item.readAt
    return <li key={item.id} className={cn('relative flex items-stretch hover:bg-muted', isUnread ? 'bg-accent/40' : 'text-muted-foreground')}>
      <Button type="button" variant="ghost"
        className="flex h-auto min-w-0 flex-1 items-start gap-3 rounded-none px-4 py-3 text-left font-normal hover:bg-transparent"
        onClick={() => { setOpen(false); setSelectedId(item.id); if (isUnread) markReadOnOpen.mutate([item.id]) }}>
        <span aria-hidden="true" className={cn('mt-0.5 flex size-8 shrink-0 items-center justify-center rounded-full', isUnread ? toneClass[tone] : 'bg-muted text-muted-foreground')}><Icon className="size-4" /></span>
        <span className="min-w-0 flex-1 space-y-0.5">
          <span className="block max-w-full truncate font-medium text-foreground">{title}</span>
          <span className="block text-sm text-muted-foreground">{eventTypeLabels[item.type as keyof typeof eventTypeLabels] ?? item.type}</span>
          {security && <span className="block text-xs text-muted-foreground">{tx('Zorunlu güvenlik bildirimi')}</span>}
          <span className="flex items-center gap-1.5 text-xs text-muted-foreground">
            {isUnread && <><span aria-hidden="true" className="size-1.5 rounded-full bg-primary" /><span className="sr-only">{tx('Okunmamış')}</span></>}
            <time dateTime={item.occurredAt} title={formatDateTime(item.occurredAt)}>{formatRelativeTime(item.occurredAt)}</time>
          </span>
        </span>
      </Button>
      {large && isUnread && <Button variant="ghost" size="icon" className="relative z-10 mr-2 mt-1.5 shrink-0 self-start" disabled={markRead.isPending} aria-label={tx('Okundu olarak işaretle: {0}', { '0': title })} onClick={() => markRead.mutate([item.id])}><Check aria-hidden="true" /></Button>}
    </li>
  }

  const selected = selectedId ? items.find((item) => item.id === selectedId) ?? null : null
  const selectedTarget = selected ? notificationTarget(selected, role, tenant?.tenantId) : null

  return <>
    <Popover open={open} onOpenChange={setOpen}>
    <PopoverTrigger render={<Button variant="outline" size="sm" aria-label={tx('Bildirimler {0} okunmamış', { '0': unread > 99 ? `99+ (${unread})` : unread })} />}>
      <Bell aria-hidden="true" className="size-4" /><StableText text={tx('Bildirimler')} className="max-sm:sr-only" />{' '}
      {unread > 0 && <Badge tone="accent" className="tabular-nums">{unread > 99 ? '99+' : unread}</Badge>}
    </PopoverTrigger>
    <PopoverContent align="end" sideOffset={8} collisionPadding={8} aria-label={tx('Bildirimler')} className="flex max-h-[min(80dvh,34rem)] w-96 max-w-[calc(100vw-1rem)] flex-col overflow-hidden p-0">
      <div className="flex items-center justify-between gap-2 border-b border-border px-4 py-2">
        <h2 className="font-medium text-foreground">{tx('Bildirimler')}</h2>
        {large && unread > 0 && <Button variant="ghost" size="sm" disabled={markRead.isPending} onClick={() => markRead.mutate(unreadItems.map((item) => item.id))}>{tx('Tümünü okundu işaretle')}</Button>}
      </div>
      <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain">
        {markRead.error && <ErrorNotice className="m-3" error={markRead.error} />}
        {markReadOnOpen.error && <ErrorNotice className="m-3" error={markReadOnOpen.error} />}
        {list.isPending ? <div role="status" aria-label={tx('Yükleniyor')} className="space-y-3 p-4"><Skeleton className="h-10 w-full" /><Skeleton className="h-10 w-full" /><Skeleton className="h-10 w-4/5" /><span className="sr-only">{tx('Yükleniyor…')}</span></div>
          : list.error && !list.data ? <ErrorNotice className="m-3" title={tx('Veriler alınamadı')} error={list.error} onRetry={() => void list.refetch()} />
          : items.length === 0 ? <EmptyState message={tx('Henüz bildiriminiz yok.')} action={<Button variant="outline" disabled={list.isFetching} onClick={() => void list.refetch()}>{tx('Yenile')}</Button>} />
          : <ul className="divide-y divide-border">{items.map(row)}</ul>}
      </div>
      {settingsHref && <div className="border-t border-border px-4 py-2">{openLink(settingsHref, 'text-sm font-medium text-primary underline-offset-4 hover:underline', tx('Bildirim ayarları'), () => setOpen(false))}</div>}
    </PopoverContent>
    </Popover>
    {selected && <NotificationDetailPanel item={selected} href={selectedTarget?.href ?? null} linkLabel={selectedTarget?.label ?? null} userId={userId} onClose={() => setSelectedId(null)} onSignOutRequest={() => { setConfirmItem(selected); setSelectedId(null) }} />}
    {confirmItem && <ConfirmDialog desktopException destructive={false} open onClose={() => setConfirmItem(null)} title={tx('Oturum sonlandırılsın mı?')} consequence={{ what: tx('Seçilen oturum sonlandırılır.'), who: confirmSession?.isCurrent ? tx('Bu cihazda çıkış yapılır.') : tx('Seçilen cihazda çıkış yapılır.'), reversible: tx('Yeniden giriş yapabilirsiniz.') }} pending={signOut.isPending} error={signOut.error} onConfirm={() => signOut.mutate()} confirmLabel={tx('Oturumu sonlandır')} />}
  </>
}
