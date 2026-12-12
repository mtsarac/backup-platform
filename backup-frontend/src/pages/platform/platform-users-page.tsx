import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { MoreHorizontal, Plus } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Badge } from '@/components/ui/badge'
import { StatusBadge } from '@/components/ui/status-badge'
import { CheckField } from '@/components/ui/check-field'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { SecretField } from '@/components/ui/secret-field'
import { useSecretValue } from '@/components/ui/secret-value'
import { PageHeader } from '@/components/ui/page-header'
import { platformCrumb } from '@/features/platform/crumbs'
import { useAssignTemporaryPassword, useCreateUser, useDisableUser, usePlatformTenants, usePlatformUsers, useUpdateUser } from '@/features/platform/hooks'
import { cancelUserDeletion, enableUser } from '@/features/platform/api'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { ListPager } from '@/features/lists/list-pager'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState, type FilterSpec, type ListState } from '@/features/lists/use-list-state'
import { FormDialog } from '@/components/ui/form-dialog'
import { TextInput } from '@/components/ui/text-input'
import type { AccountRole, PlatformUser } from '@/features/platform/types'
import { ApiError, isForbidden } from '@/lib/api/client'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { actionName } from '@/lib/accessible-name'

const tenantPickerConfig = { pageKey: 'tenants-page', sort: { first: { name: 'asc' }, default: { key: 'name', dir: 'asc' } } } as const

function UserDialog({ user, onClose, onSaved }: { user?: PlatformUser; onClose: () => void; onSaved: (name: string) => void }) {
  useLanguage()
  const [username, setUsername] = useState(user?.username ?? '')
  const [email, setEmail] = useState(user?.email ?? '')
  const [displayName, setDisplayName] = useState(user?.displayName ?? '')
  const [role, setRole] = useState<AccountRole>(user?.role ?? 'UserAdmin')
  const [tenantIds, setTenantIds] = useState<string[]>([])
  const tenantList = useListState(tenantPickerConfig)
  const password = useSecretValue()
  const create = useCreateUser()
  const update = useUpdateUser(user?.userId ?? '')
  const mutation = user ? update : create
  const invalidField = mutation.error instanceof ApiError ? mutation.error.field : undefined
  function close() {
    tenantList.setPage(1)
    onClose()
  }
  function submit() {
    const input = { username: username.trim(), email: email.trim(), displayName: displayName.trim(), role }
    const options = { onSuccess: () => { onSaved(input.displayName); close() } }
    if (user) update.mutate(input, options)
    else create.mutate({ ...input, password: password.take(), tenantIds: role === 'UserAdmin' ? tenantIds : [] }, options)
  }
  return <FormDialog title={user ? tx('Kullanıcı düzenle') : tx('Yeni kullanıcı')} submitLabel={user ? tx('Kaydet') : tx('Kullanıcı oluştur')} pendingLabel={tx('Kaydediliyor…')} pending={mutation.isPending} onSubmit={submit} onClose={close} error={mutation.error} disabled={!user && role === 'UserAdmin' && tenantIds.length === 0}>
    <Field label={tx('Kullanıcı adı')} required>{(control) => <TextInput {...control} value={username} required autoComplete="off" aria-invalid={invalidField === 'username'} onChange={(event) => setUsername(event.target.value)} />}</Field>
    <Field label={tx('E-posta')} required>{(control) => <TextInput {...control} type="email" value={email} required autoComplete="off" aria-invalid={invalidField === 'email'} onChange={(event) => setEmail(event.target.value)} />}</Field>
    <Field label={tx('Görünen ad')} required>{(control) => <TextInput {...control} value={displayName} required autoComplete="off" aria-invalid={invalidField === 'displayName'} onChange={(event) => setDisplayName(event.target.value)} />}</Field>
    {!user && <SecretField label={tx('Şifre')} required value={password.value} invalid={invalidField === 'password'} onChange={password.set} />}
    <Field label={tx('Rol')}>{(control) => <Select value={role} onValueChange={(value) => setRole(value as AccountRole)}>
      <SelectTrigger {...control} aria-invalid={invalidField === 'role'}><SelectValue>{(value: AccountRole) => tx(value)}</SelectValue></SelectTrigger>
      <SelectContent><SelectItem value="UserAdmin">{tx('UserAdmin')}</SelectItem><SelectItem value="PlatformAdmin">{tx('PlatformAdmin')}</SelectItem></SelectContent>
    </Select>}</Field>
    {!user && role === 'UserAdmin' && <TenantSelection state={tenantList} selected={tenantIds} setSelected={setTenantIds} invalid={invalidField === 'tenantIds'} />}
  </FormDialog>
}

function TemporaryPasswordDialog({ user, onClose, onAssigned }: { user: PlatformUser; onClose: () => void; onAssigned: (name: string) => void }) {
  useLanguage()
  const tempPassword = useSecretValue()
  const mutation = useAssignTemporaryPassword(user.userId)
  const invalidField = mutation.error instanceof ApiError ? mutation.error.field : undefined
  function submit() {
    mutation.mutate(tempPassword.take(), { onSuccess: () => { onAssigned(user.displayName); onClose() } })
  }
  return <FormDialog title={tx('Geçici şifre ata')} submitLabel={tx('Geçici şifre ata')} pendingLabel={tx('Atanıyor…')} pending={mutation.isPending} onSubmit={submit} onClose={onClose} error={mutation.error}>
    <p className="text-sm text-muted-foreground">{tx('Geçici şifre atandığında kullanıcının tüm açık oturumları sonlandırılır ve sonraki girişinde şifresini değiştirmesi zorunlu tutulur.')}</p>
    <SecretField label={tx('Geçici şifre')} hint={tx('En az 12 karakter olmalıdır.')} required value={tempPassword.value} invalid={invalidField === 'temporaryPassword'} onChange={tempPassword.set} />
  </FormDialog>
}

function TenantSelection({ state, selected, setSelected, invalid }: { state: ListState<'name', Record<never, FilterSpec>>; selected: string[]; setSelected: (ids: string[]) => void; invalid: boolean }) {
  const tenants = usePlatformTenants(toServerQuery(state))
  return <fieldset className="space-y-2" aria-invalid={invalid}>
    <legend className="text-sm font-medium">{tx('Çalışma alanları (en az birini seçin)')}</legend>
    <QueryState isPending={tenants.isPending} error={tenants.error}>
      {tenants.data?.items.map((tenant) => <CheckField key={tenant.tenantId} label={tenant.name} checked={selected.includes(tenant.tenantId)} onChange={(event) => setSelected(event.target.checked ? [...selected, tenant.tenantId] : selected.filter((id) => id !== tenant.tenantId))} />)}
      {tenants.data && <ListPager state={state} total={tenants.data.totalCount} disabled={tenants.isFetching} label={tx('Çalışma alanı sayfaları')} />}
    </QueryState>
  </fieldset>
}

const userListConfig = {
  search: true,
  sort: {
    first: { displayName: 'asc', username: 'asc', email: 'asc', role: 'asc', membershipCount: 'asc', isDisabled: 'asc' },
    default: { key: 'displayName', dir: 'asc' },
  },
} as const

export function PlatformUsersPage() {
  useLanguage()
  const large = useLargeScreen()
  const state = useListState(userListConfig)
  const query = usePlatformUsers(toServerQuery(state))
  const [creating, setCreating] = useState(false)
  const [editing, setEditing] = useState<PlatformUser | null>(null)
  const [disablingUser, setDisablingUser] = useState<PlatformUser | null>(null)
  const [assigningTemp, setAssigningTemp] = useState<PlatformUser | null>(null)
  const [disableReason, setDisableReason] = useState('')
  const [actionError, setActionError] = useState<unknown>(null)
  const [saved, setSaved] = useState<{ name: string; created: boolean; action?: string } | null>(null)
  const disableMutation = useDisableUser(disablingUser?.userId ?? '')
  const data = query.data
  const columns: Column<PlatformUser>[] = [
    { key: 'displayName', sortable: true, card: 'title', header: tx('Ad'), render: (user) => <span className="font-medium">{user.displayName}</span> },
    { key: 'role', sortable: true, header: tx('Platform rolü'), render: (user) => <Badge tone={user.role === 'PlatformAdmin' ? 'accent' : 'neutral'}>{tx(user.role)}</Badge> },
    { key: 'isDisabled', sortable: true, card: 'status', header: tx('Durum'), render: (user) => <StatusBadge domain="general" status={user.isDisabled ? 'Disabled' : 'Active'} /> },
    { key: 'username', sortable: true, header: tx('Kullanıcı adı'), render: (user) => user.username },
    { key: 'membershipCount', sortable: true, header: tx('Çalışma alanı üyelikleri'), render: (user) => user.membershipCount },
    { key: 'email', sortable: true, header: tx('E-posta'), render: (user) => user.email },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (user: PlatformUser) => <DropdownMenu>
      <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), user.displayName)} />}>
        <MoreHorizontal aria-hidden="true" className="size-4" />
      </DropdownMenuTrigger>
      <DropdownMenuContent>
        <DropdownMenuItem onClick={() => { setSaved(null); setEditing(user) }}>{tx('Düzenle')}</DropdownMenuItem>
        <DropdownMenuItem onClick={() => { setSaved(null); setAssigningTemp(user) }}>{tx('Geçici şifre ata')}</DropdownMenuItem>
        {user.deletionRequestedAt && <DropdownMenuItem onClick={async () => {
          setSaved(null); setActionError(null)
          try {
            await cancelUserDeletion(user.userId)
            setSaved({ name: user.displayName, created: false, action: 'deletion-cancelled' })
            void query.refetch()
          } catch (e) { setActionError(e) }
        }}>{tx('Hesap silme isteğini iptal et')}</DropdownMenuItem>}
        {user.isManuallyDisabled
          ? <DropdownMenuItem onClick={async () => {
            setSaved(null); setActionError(null)
            try {
              await enableUser(user.userId)
              setSaved({ name: user.displayName, created: false, action: 'enabled' })
              void query.refetch()
            } catch (e) { setActionError(e) }
          }}>{tx('Etkinleştir')}</DropdownMenuItem>
          : <DropdownMenuItem variant="destructive" onClick={() => { disableMutation.reset(); setSaved(null); setActionError(null); setDisableReason(''); setDisablingUser(user) }}>{tx('Devre dışı bırak')}</DropdownMenuItem>}
      </DropdownMenuContent>
    </DropdownMenu> }] : []),
  ]
  const empty = data?.totalCount === 0 && !state.filtering
  const newUser = large ? <Button onClick={() => { setSaved(null); setCreating(true) }}><Plus aria-hidden="true" />{tx('Yeni kullanıcı')}</Button> : null
  const emptyMessage = data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Aramaya uygun kullanıcı bulunamadı.') : tx('Henüz kullanıcı yok.')
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb]} title={tx('Kullanıcılar')} description={tx('Platform Yöneticisi yetkisi çalışma alanı rolü değildir; üyelikler çalışma alanı sayfasından yönetilir.')} actions={!empty && newUser} />
    {saved && <Notice tone="success">{saved.action === 'temp' ? tx('“{0}” kullanıcısına geçici şifre atandı.', { '0': saved.name }) : saved.action === 'enabled' ? tx('“{0}” kullanıcısı etkinleştirildi.', { '0': saved.name }) : saved.action === 'disabled' ? tx('“{0}” kullanıcısı devre dışı bırakıldı.', { '0': saved.name }) : saved.action === 'deletion-cancelled' ? tx('“{0}” kullanıcısının hesap silme isteği iptal edildi.', { '0': saved.name }) : saved.created ? tx('“{0}” kullanıcısı oluşturuldu.', { '0': saved.name }) : tx('“{0}” kullanıcısı kaydedildi.', { '0': saved.name })}</Notice>}
    {Boolean(actionError) && <ErrorNotice error={actionError} />}
    <ListToolbar state={state} label={tx('Kullanıcı filtreleri')} total={data?.totalCount} search={{ label: tx('Kullanıcı ara'), placeholder: tx('Ad veya kullanıcı adı') }} />
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={tx('Kullanıcılar')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(user) => user.userId}
          isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
          emptyMessage={emptyMessage} emptyAction={empty ? newUser : undefined} onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data?.totalCount ? { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, disabled: query.isFetching } : undefined} />}
    {(creating || editing) && <UserDialog user={editing ?? undefined} onClose={() => { setCreating(false); setEditing(null) }} onSaved={(name) => setSaved({ name, created: creating })} />}
    {disablingUser && <ConfirmDialog open onClose={() => setDisablingUser(null)} destructive title={tx('Kullanıcıyı devre dışı bırak')} confirmLabel={tx('Devre dışı bırak')} pending={disableMutation.isPending} error={disableMutation.error}
      consequence={{
        what: tx('“{0}” hesabının tüm açık oturumları anında sonlandırılır ve giriş yapması engellenir.', { '0': disablingUser.displayName }),
        who: tx('Yalnızca bu kullanıcı etkilenir; hesap ve çalışma alanı üyelikleri silinmez.'),
        reversible: tx('Evet. Hesabı daha sonra yeniden etkinleştirebilirsiniz.'),
      }}
      onConfirm={() => {
        disableMutation.mutate(disableReason.trim() || undefined, {
          onSuccess: () => { setSaved({ name: disablingUser.displayName, created: false, action: 'disabled' }); setDisablingUser(null); void query.refetch() },
        })
      }}>
      <Field label={tx('Devre dışı bırakma nedeni')}>{(control) => <TextInput {...control} value={disableReason} placeholder={tx('İsteğe bağlı açıklama')} onChange={(e) => setDisableReason(e.target.value)} />}</Field>
    </ConfirmDialog>}
    {assigningTemp && <TemporaryPasswordDialog user={assigningTemp} onClose={() => setAssigningTemp(null)} onAssigned={(name) => { setSaved({ name, created: false, action: 'temp' }) }} />}
  </div>
}
