import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { Section } from '@/components/ui/section'
import { PageHeader } from '@/components/ui/page-header'
import { AccountTabs } from '@/pages/account/account-layout'
import { useAuth } from '@/features/auth/use-auth'
import { usePageTitle } from '@/hooks/use-page-title'
import { useLargeScreen } from '@/hooks/use-large-screen'
import type { AccountSession } from '@/features/auth/types'
import { apiRequest } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { deviceName } from './device-name'
import { useClientTable } from '@/features/lists/use-client-table'


export function SessionsPage({ embedded = false }: { embedded?: boolean }) {
  useLanguage()
  usePageTitle(tx('Oturumlarım'))
  const large = useLargeScreen()
  const { clearAuth } = useAuth()
  const cache = useQueryClient()
  const sessions = useQuery({ queryKey: ['auth', 'sessions'], queryFn: ({ signal }) => apiRequest<AccountSession[]>('auth/sessions', { signal }) })
  const [selected, setSelected] = useState<AccountSession | 'all' | null>(null)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>(null)
  async function revoke() {
    if (!selected || pending) return
    setPending(true)
    setError(null)
    try {
      await apiRequest<void>(selected === 'all' ? 'auth/sessions' : `auth/sessions/${encodeURIComponent(selected.id)}`, { method: 'DELETE' })
      if (selected === 'all' || selected.isCurrent) {
        cache.removeQueries({ queryKey: ['auth', 'sessions'] })
        await clearAuth()
      } else {
        await cache.invalidateQueries({ queryKey: ['auth', 'sessions'] })
        setSelected(null)
      }
    } catch (error) { setError(error) } finally { setPending(false) }
  }
  const all = selected === 'all'
  const table = useClientTable<AccountSession, 'device' | 'ipAddress' | 'lastActivityAt'>({
    rows: sessions.data ?? [],
    searchText: session => `${deviceName(session.device)} ${session.ipAddress ?? ''}`,
    sortValue: (session, key) => key === 'device' ? deviceName(session.device) : key === 'ipAddress' ? session.ipAddress ?? '' : session.lastActivityAt,
    first: { device: 'asc', ipAddress: 'asc', lastActivityAt: 'desc' },
    defaultSort: { key: 'lastActivityAt', dir: 'desc' },
  })
  const columns: Column<AccountSession>[] = [
    { key: 'device', card: 'title', header: tx('Cihaz'), sortable: true, render: session => <span className="flex flex-wrap items-center gap-1"><span className="font-semibold text-foreground">{deviceName(session.device)}</span>{session.isCurrent && <span className="text-sm font-normal text-muted-foreground">· {tx('Bu oturum')}</span>}</span> },
    { key: 'ipAddress', header: tx('IP adresi'), sortable: true, render: session => session.ipAddress || tx('Bilinmiyor') },
    { key: 'lastActivityAt', header: tx('Son etkinlik'), sortable: true, render: session => formatDateTime(session.lastActivityAt) },
    ...(large ? [] : [{ key: 'revoke', card: 'actions' as const, header: tx('İşlemler'), render: (session: AccountSession) => <Button size="sm" variant="outline" disabled={pending} onClick={() => { setError(null); setSelected(session) }}>{tx('Oturumu sonlandır')}</Button> }]),
  ]
  return <div className="space-y-6">
    {embedded ? <div className="space-y-1"><h2 className="text-lg font-semibold text-foreground">{tx('Oturumlarım')}</h2><p className="text-sm text-muted-foreground">{tx('Etkin oturumlarınızı görüntüleyin ve sonlandırın.')}</p></div> : <PageHeader title={tx('Oturumlarım')} description={tx('Etkin oturumlarınızı görüntüleyin ve sonlandırın.')} actions={<Button variant="destructive" disabled={!sessions.data?.length || pending} onClick={() => { setError(null); setSelected('all') }}>{tx('Tüm oturumları sonlandır')}</Button>} tabs={<AccountTabs />} />}
    <DataTable caption={tx('Oturumlar')} rows={table.items} columns={columns} keyExtractor={session => session.id}
      sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'device' | 'ipAddress' | 'lastActivityAt', dir) }}
      toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Oturum ara'), placeholder: tx('Cihaz veya IP adresi') }, onClear: () => table.setSearch('') }}
      pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
      isPending={sessions.isPending} error={sessions.error} onRetry={() => void sessions.refetch()}
      emptyMessage={tx('Henüz etkin oturum görünmüyor.')}
      details={session => session.device ? [{ label: tx('Tarayıcı bilgisi'), value: session.device }] : undefined}
      rowActions={session => <DropdownMenuItem disabled={pending} onClick={() => { setError(null); setSelected(session) }}>{tx('Oturumu sonlandır')}</DropdownMenuItem>}
      rowActionsLabel={session => deviceName(session.device)} />
    {embedded && <Section tone="danger" title={tx('Tehlikeli bölge')} description={tx('Geri alınamayan oturum işlemleri.')}>
      <div className="space-y-4"><AllSessionsAction /></div>
    </Section>}
    <ConfirmDialog desktopException destructive={false} open={selected !== null} onClose={() => setSelected(null)} title={all ? tx('Tüm oturumlar sonlandırılsın mı?') : tx('Oturum sonlandırılsın mı?')} consequence={{ what: all ? tx('Tüm oturumlarınız sonlandırılır.') : tx('Seçilen oturum sonlandırılır.'), who: all ? tx('Bu cihaz dahil tüm cihazlarda çıkış yapılır.') : selected?.isCurrent ? tx('Bu cihazda çıkış yapılır.') : tx('Seçilen cihazda çıkış yapılır.'), reversible: tx('Yeniden giriş yapabilirsiniz.') }} pending={pending} error={error} onConfirm={() => { void revoke() }} confirmLabel={all ? tx('Tüm oturumları sonlandır') : tx('Oturumu sonlandır')} />
  </div>
}

export function AllSessionsAction() {
  useLanguage()
  const { clearAuth } = useAuth()
  const cache = useQueryClient()
  const sessions = useQuery({ queryKey: ['auth', 'sessions'], queryFn: ({ signal }) => apiRequest<AccountSession[]>('auth/sessions', { signal }) })
  const [confirming, setConfirming] = useState(false)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>(null)
  async function revokeAll() {
    if (pending) return
    setPending(true)
    setError(null)
    try {
      await apiRequest<void>('auth/sessions', { method: 'DELETE' })
      cache.removeQueries({ queryKey: ['auth', 'sessions'] })
      await clearAuth()
    } catch (error) { setError(error) } finally { setPending(false) }
  }
  return <>
    <p className="text-sm text-muted-foreground">{tx('Bu cihaz dahil tüm cihazlardan çıkış yapılır.')}</p>
    <Button variant="destructive" disabled={!sessions.data?.length || pending} onClick={() => { setError(null); setConfirming(true) }}>{tx('Tüm oturumları sonlandır')}</Button>
    <ConfirmDialog desktopException destructive={false} open={confirming} onClose={() => setConfirming(false)} title={tx('Tüm oturumlar sonlandırılsın mı?')}
      consequence={{ what: tx('Tüm oturumlarınız sonlandırılır.'), who: tx('Bu cihaz dahil tüm cihazlarda çıkış yapılır.'), reversible: tx('Yeniden giriş yapabilirsiniz.') }}
      pending={pending} error={error} onConfirm={() => { void revokeAll() }} confirmLabel={tx('Tüm oturumları sonlandır')} />
  </>
}
