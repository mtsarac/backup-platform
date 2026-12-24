import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Badge } from '@/components/ui/badge'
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
  const [scope, setScope] = useState('')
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
  const allSessions = sessions.data ?? []
  const filtered = allSessions.filter(session => !scope || (scope === 'current' ? session.isCurrent : !session.isCurrent))
  const table = useClientTable<AccountSession, 'device' | 'ipAddress' | 'lastActivityAt'>({
    rows: filtered,
    searchText: session => `${deviceName(session.device)} ${session.ipAddress ?? ''}`,
    sortValue: (session, key) => key === 'device' ? deviceName(session.device) : key === 'ipAddress' ? session.ipAddress : session.lastActivityAt,
    first: { device: 'asc', ipAddress: 'asc', lastActivityAt: 'desc' },
    defaultSort: { key: 'lastActivityAt', dir: 'desc' },
  })
  const columns: Column<AccountSession>[] = [
    { key: 'device', card: 'title', header: tx('Cihaz'), sortable: true, render: session => <span className="flex flex-wrap items-center gap-1"><span className="font-semibold text-foreground">{deviceName(session.device)}</span>{session.isCurrent && <Badge>{tx('Bu oturum')}</Badge>}</span> },
    { key: 'ipAddress', header: tx('IP adresi'), sortable: true, render: session => session.ipAddress || tx('Bilinmiyor') },
    { key: 'lastActivityAt', header: tx('Son etkinlik'), sortable: true, render: session => formatDateTime(session.lastActivityAt) },
    ...(large ? [] : [{ key: 'revoke', card: 'actions' as const, header: tx('İşlemler'), render: (session: AccountSession) => <Button size="sm" variant="outline" disabled={pending} onClick={() => { setError(null); setSelected(session) }}>{tx('Oturumu sonlandır')}</Button> }]),
  ]
  const clearFilters = () => { table.setSearch(''); setScope('') }
  const list = <DataTable caption={tx('Oturumlar')} rows={table.items} columns={columns} keyExtractor={session => session.id}
      sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'device' | 'ipAddress' | 'lastActivityAt', dir) }}
      toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Oturum ara'), placeholder: tx('Cihaz veya IP adresi') }, facets: [{ key: 'scope', label: tx('Oturum'), value: scope, options: [
        { value: '', label: tx('Tümü'), count: allSessions.length },
        { value: 'current', label: tx('Bu oturum'), count: allSessions.filter(session => session.isCurrent).length },
        { value: 'other', label: tx('Diğer oturumlar'), count: allSessions.filter(session => !session.isCurrent).length },
      ], onChange: value => { setScope(value); table.setPage(1) } }], active: Boolean(scope || table.search), onClear: clearFilters }}
      filtering={Boolean(scope || table.filtering)} onClearFilters={scope || table.filtering ? clearFilters : undefined}
      pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
      isPending={sessions.isPending} error={sessions.error} onRetry={() => void sessions.refetch()}
      emptyMessage={tx('Henüz etkin oturum görünmüyor.')}
      details={session => session.device ? [{ label: tx('Tarayıcı bilgisi'), value: session.device }] : undefined}
      rowActions={session => <DropdownMenuItem disabled={pending} onClick={() => { setError(null); setSelected(session) }}>{tx('Oturumu sonlandır')}</DropdownMenuItem>}
      rowActionsLabel={session => deviceName(session.device)} />
  const description = tx('Etkin oturumlarınızı görüntüleyin ve sonlandırın.')
  const endAll = <Button variant="destructive" disabled={!sessions.data?.length || pending} onClick={() => { setError(null); setSelected('all') }}>{tx('Tüm oturumları sonlandır')}</Button>
  return <div className="space-y-6">
    {embedded
      ? <Section card flush title={tx('Oturumlarım')} description={description} actions={endAll}>{list}</Section>
      : <><PageHeader title={tx('Oturumlarım')} description={description} actions={endAll} tabs={<AccountTabs />} />{list}</>}
    <ConfirmDialog desktopException destructive={false} open={selected !== null} onClose={() => setSelected(null)} title={all ? tx('Tüm oturumlar sonlandırılsın mı?') : tx('Oturum sonlandırılsın mı?')} consequence={{ what: all ? tx('Tüm oturumlarınız sonlandırılır.') : tx('Seçilen oturum sonlandırılır.'), who: all ? tx('Bu cihaz dahil tüm cihazlarda çıkış yapılır.') : selected?.isCurrent ? tx('Bu cihazda çıkış yapılır.') : tx('Seçilen cihazda çıkış yapılır.'), reversible: tx('Yeniden giriş yapabilirsiniz.') }} pending={pending} error={error} onConfirm={() => { void revoke() }} confirmLabel={all ? tx('Tüm oturumları sonlandır') : tx('Oturumu sonlandır')} />
  </div>
}
