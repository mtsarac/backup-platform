import { tx, useLanguage } from '@/lib/i18n'
import { useRef, useState, type FormEvent, type RefObject } from 'react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { MoreHorizontal } from 'lucide-react'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { isForbidden } from '@/lib/api/client'
import { errorMessage, platformOnlyMessage } from '@/lib/api/failure-messages'
import { useAddMembership, usePlatformMemberships, usePlatformUsers, useRemoveMembership } from './hooks'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { SearchForm } from './search-form'
import type { PlatformMembership } from './types'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { actionName } from '@/lib/accessible-name'


function AddMemberForm({ tenantId, formRef }: { tenantId: string; formRef: RefObject<HTMLDivElement | null> }) {
  useLanguage()
  const [userSearch, setUserSearch] = useState('')
  const [userId, setUserId] = useState('')
  const [added, setAdded] = useState('')
  const users = usePlatformUsers({ search: userSearch, page: 1, pageSize: 20 })
  const add = useAddMembership(tenantId)
  const candidates = users.data?.items.filter((user) => user.role === 'UserAdmin') ?? []
  function submit(event: FormEvent) {
    event.preventDefault()
    setAdded('')
    const chosen = users.data?.items.find((user) => user.userId === userId)
    add.mutate(userId, { onSuccess: () => { setUserId(''); setAdded(chosen?.displayName ?? '') } })
  }
  return <Section title={tx("Üye ekle")} description={tx("Var olan bir kullanıcıyı bu çalışma alanına ekleyin. Kullanıcı hesabı burada oluşturulmaz.")}>
    <div ref={formRef} className="space-y-4">
      <div className="flex max-w-xl"><SearchForm label={tx("Kullanıcı ara")} value={userSearch} onSearch={(value) => { setUserSearch(value); setUserId('') }} placeholder={tx("Ad veya kullanıcı adı")} /></div>
      <form onSubmit={submit} className="grid items-end gap-4 sm:grid-cols-[minmax(0,1fr)_auto]">
        <Field label={tx("Kullanıcı")}>{(control) => <Select value={userId || null} onValueChange={(value) => setUserId(value ?? '')} disabled={users.isPending || users.isPlaceholderData}>
          <SelectTrigger {...control}><SelectValue placeholder={users.isPending ? tx('Kullanıcılar yükleniyor…') : users.error ? tx('Kullanıcılar alınamadı') : tx('Kullanıcı seçin')}>{(value: string | null) => candidates.find((user) => user.userId === value)?.displayName}</SelectValue></SelectTrigger>
          <SelectContent>{candidates.map((user) => <SelectItem key={user.userId} value={user.userId}>{user.displayName}{user.username && ` (${user.username})`}</SelectItem>)}</SelectContent>
        </Select>}</Field>
        <Button type="submit" disabled={!userId || add.isPending}>{add.isPending ? tx('Ekleniyor…') : tx('Üye ekle')}</Button>
      </form>
      {users.error && <p role="alert" className="text-sm text-error">{errorMessage(users.error)}</p>}
      {users.data && users.data.totalCount > users.data.items.length && <p className="text-sm text-muted-foreground">{tx("İlk")}{' '}{users.data.items.length}{' '}{tx("kullanıcı gösteriliyor; listeyi daraltmak için arayın.")}</p>}
      {add.error && <p role="alert" className="text-sm text-error">{errorMessage(add.error)}</p>}
      {added && <Notice tone="success">“{added}{tx("” tenant'a eklendi.")}</Notice>}
    </div>
  </Section>
}

const memberListConfig = {
  search: true,
  pageKey: 'members-page',
  paramPrefix: 'members-',
  sort: { first: { displayName: 'asc', username: 'asc' }, default: { key: 'displayName', dir: 'asc' } },
} as const

export function MembershipsSection({ tenantId, tenantName }: { tenantId: string; tenantName: string }) {
  useLanguage()
  const large = useLargeScreen()
  const state = useListState(memberListConfig)
  const query = usePlatformMemberships(tenantId, toServerQuery(state))
  const remove = useRemoveMembership(tenantId)
  const [selected, setSelected] = useState<PlatformMembership | null>(null)
  const formRef = useRef<HTMLDivElement>(null)
  const data = query.data
  const columns: Column<PlatformMembership>[] = [
    { key: 'displayName', sortable: true, header: tx('Ad'), wrap: true, render: (member) => <span className="font-medium">{member.displayName}</span> },
    { key: 'username', sortable: true, header: tx('Kullanıcı adı'), wrap: true, render: (member) => member.loginIdentifier ?? '-' },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (member: PlatformMembership) => <DropdownMenu>
      <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), member.displayName)} />}>
        <MoreHorizontal aria-hidden="true" className="size-4" />
      </DropdownMenuTrigger>
      <DropdownMenuContent>
        <DropdownMenuItem variant="destructive" onClick={() => { remove.reset(); setSelected(member) }}>{tx('Kaldır')}</DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu> }] : []),
  ]
  return <div className="space-y-6">
    {large && <AddMemberForm tenantId={tenantId} formRef={formRef} />}
    <ListToolbar state={state} label={tx('Üye filtreleri')} total={data?.totalCount} search={{ label: tx('Üye ara'), placeholder: tx('Ad veya kullanıcı adı') }} />
    <Section title={tx("Üyelikler")} description={tx("Üyeliği kaldırmak kullanıcı hesabını silmez.")}>
      {isForbidden(query.error)
        ? <AccessDenied what={platformOnlyMessage()} />
        : <DataTable caption={tx('Üyelikler')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(member) => member.userId}
            isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
            emptyMessage={data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Aramaya uygun üye bulunamadı.') : tx("Bu tenant'ın henüz üyesi yok.")}
            emptyAction={large && data?.totalCount === 0 && !state.filtering ? <Button onClick={() => formRef.current?.querySelector('input')?.focus()}>{tx("İlk üyeyi ekle")}</Button> : undefined}
            onClearFilters={state.filtering ? state.clear : undefined}
            pagination={data?.totalCount ? { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, disabled: query.isFetching } : undefined} />}
    </Section>
    <ConfirmDialog open={Boolean(selected)} onClose={() => setSelected(null)} title={tx("Üyelik kaldırılsın mı?")} confirmLabel={tx("Üyeliği kaldır")}
      consequence={{
        what: selected && tx("{0} kullanıcısı “{1}” çalışma alanından çıkarılır.", { "0": selected.displayName, "1": tenantName }),
        who: tx("Yalnızca bu kullanıcının bu çalışma alanındaki erişimi etkilenir; kullanıcı hesabı silinmez."),
        reversible: tx("Evet. Kullanıcıyı yeniden ekleyebilirsiniz."),
      }}
      pending={remove.isPending} error={remove.error}
      onConfirm={() => { if (selected) remove.mutate(selected.userId, { onSuccess: () => setSelected(null) }) }} />
  </div>
}
