import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Plus } from 'lucide-react'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { AccessDenied } from '@/components/auth/access-denied'
import { Badge } from '@/components/ui/badge'
import { StatusBadge } from '@/components/ui/status-badge'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { PasswordField } from '@/components/ui/password-field'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { Link } from 'react-router-dom'
import { useSecretValue } from '@/components/ui/secret-value'
import { PageHeader } from '@/components/ui/page-header'
import { useAssignTemporaryPassword, useCreateUser, useDisableUser, usePlatformTenants, usePlatformUsers, useUpdateUser } from '@/features/platform/hooks'
import { cancelUserDeletion, enableUser } from '@/features/platform/api'
import { pastLastPageMessage } from '@/features/lists/list-messages'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { FormDialog } from '@/components/ui/form-dialog'
import { TextInput } from '@/components/ui/text-input'
import type { AccountRole, PlatformUser } from '@/features/platform/types'
import { isForbidden } from '@/lib/api/client'
import { describeError, platformOnlyMessage } from '@/lib/api/failure-messages'

function UserDialog({ user, onClose, onSaved }: { user?: PlatformUser; onClose: () => void; onSaved: (name: string) => void }) {
  useLanguage()
  const [username, setUsername] = useState(user?.username ?? '')
  const [email, setEmail] = useState(user?.email ?? '')
  const [displayName, setDisplayName] = useState(user?.displayName ?? '')
  const [role, setRole] = useState<AccountRole>(user?.role ?? 'UserAdmin')
  const [tenantId, setTenantId] = useState('')
  const [tenantLabel, setTenantLabel] = useState('')
  const password = useSecretValue()
  const create = useCreateUser()
  const update = useUpdateUser(user?.userId ?? '')
  const mutation = user ? update : create
  const fieldErrors = mutation.error ? describeError(mutation.error).fieldErrors : undefined
  function close() {
    onClose()
  }
  function submit() {
    const input = { username: username.trim(), email: email.trim(), displayName: displayName.trim(), role }
    const options = { onSuccess: () => { onSaved(input.displayName); close() } }
    if (user) update.mutate(input, options)
    else create.mutate({ ...input, password: password.take(), tenantIds: role === 'UserAdmin' && tenantId ? [tenantId] : [] }, options)
  }
  return <FormDialog title={user ? tx('Kullanıcı düzenle') : tx('Yeni kullanıcı')} submitLabel={user ? tx('Kaydet') : tx('Kullanıcı oluştur')} pendingLabel={tx('Kaydediliyor…')} pending={mutation.isPending} onSubmit={submit} onClose={close} error={fieldErrors ? undefined : mutation.error} disabled={!user && role === 'UserAdmin' && !tenantId}>
    <Field label={tx('Kullanıcı adı')} required error={fieldErrors?.username}>{(control) => <TextInput {...control} value={username} required autoComplete="off" onChange={(event) => setUsername(event.target.value)} />}</Field>
    <Field label={tx('E-posta')} hint={tx('İsteğe bağlı. E-posta yoksa parola sıfırlama kullanılamaz; yönetici parolayı sıfırlayabilir.')} error={fieldErrors?.email}>{(control) => <TextInput {...control} type="email" value={email} placeholder={tx('İsteğe bağlı')} autoComplete="off" onChange={(event) => setEmail(event.target.value)} />}</Field>
    <Field label={tx('Görünen ad')} required error={fieldErrors?.displayName}>{(control) => <TextInput {...control} value={displayName} required autoComplete="off" onChange={(event) => setDisplayName(event.target.value)} />}</Field>
    {!user && <PasswordField label={tx('Şifre')} required hint={tx('Kullanıcı ilk girişinde parolayı değiştirmek zorundadır.')} error={fieldErrors?.password} value={password.value} onChange={password.set} />}
    <Field label={tx('Rol')}>{(control) => <Select value={role} onValueChange={(value) => setRole(value as AccountRole)}>
      <SelectTrigger {...control}><SelectValue>{(value: AccountRole) => tx(value)}</SelectValue></SelectTrigger>
      <SelectContent><SelectItem value="UserAdmin">{tx('UserAdmin')}</SelectItem><SelectItem value="PlatformAdmin">{tx('PlatformAdmin')}</SelectItem></SelectContent>
    </Select>}</Field>
    {!user && role === 'UserAdmin' && <TenantPicker value={tenantId} selectedLabel={tenantLabel} onChange={(id, label) => { setTenantId(id); setTenantLabel(label) }} error={fieldErrors?.tenantIds} />}
  </FormDialog>
}

function TemporaryPasswordDialog({ user, onClose, onAssigned }: { user: PlatformUser; onClose: () => void; onAssigned: (name: string) => void }) {
  useLanguage()
  const tempPassword = useSecretValue()
  const mutation = useAssignTemporaryPassword(user.userId)
  const fieldErrors = mutation.error ? describeError(mutation.error).fieldErrors : undefined
  function submit() {
    mutation.mutate(tempPassword.take(), { onSuccess: () => { onAssigned(user.displayName); onClose() } })
  }
  return <FormDialog title={tx('Geçici şifre ata')} submitLabel={tx('Geçici şifre ata')} pendingLabel={tx('Atanıyor…')} pending={mutation.isPending} onSubmit={submit} onClose={onClose} error={fieldErrors ? undefined : mutation.error}>
    <p className="text-sm text-muted-foreground">{tx('Geçici şifre atandığında kullanıcının tüm açık oturumları sonlandırılır ve sonraki girişinde şifresini değiştirmesi zorunlu tutulur.')}</p>
    <PasswordField label={tx('Geçici şifre')} required error={fieldErrors?.temporaryPassword} value={tempPassword.value} onChange={tempPassword.set} />
  </FormDialog>
}

function TenantPicker({ value, selectedLabel, onChange, error }: { value: string; selectedLabel: string; onChange: (id: string, label: string) => void; error?: string }) {
  const [search, setSearch] = useState('')
  const tenants = usePlatformTenants({ search: search || undefined, page: 1, pageSize: 25, sort: 'name', dir: 'asc' })
  const options = (tenants.data?.items ?? []).map((tenant) => ({ value: tenant.tenantId, label: tenant.name }))
  return <div className="space-y-2">
    <SearchablePicker label={tx('Çalışma alanı')} value={value} selectedLabel={selectedLabel} placeholder={tx('Çalışma alanı ara')} options={options} onSearchChange={setSearch} onChange={(id) => onChange(id, options.find((option) => option.value === id)?.label ?? '')} />
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {tenants.data && tenants.data.totalCount === 0 && <p className="text-sm text-muted-foreground">{tx('Kullanıcı tek çalışma alanına üye olur. Henüz çalışma alanı yok.')} <Link className="underline underline-offset-2" to="/platform/tenants">{tx('Çalışma alanı oluşturun')}</Link></p>}
  </div>
}

const userListConfig = {
  search: true,
  filters: { role: ['PlatformAdmin', 'UserAdmin'], disabled: ['true', 'false'] },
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
    { key: 'username', sortable: true, hideBelowWide: true, header: tx('Kullanıcı adı'), render: (user) => user.username },
    { key: 'membershipCount', sortable: true, hideBelowWide: true, header: tx('Çalışma alanı üyelikleri'), render: (user) => user.membershipCount },
    { key: 'email', sortable: true, hideBelowWide: true, header: tx('E-posta'), render: (user) => user.email ?? <span className="text-muted-foreground">{tx('E-posta belirtilmemiş')}</span> },
  ]
  const rowActions = (user: PlatformUser) => <>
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
  </>
  const empty = data?.totalCount === 0 && !state.filtering
  const newUser = large ? <Button onClick={() => { setSaved(null); setCreating(true) }}><Plus aria-hidden="true" />{tx('Yeni kullanıcı')}</Button> : null
  const emptyMessage = data && data.totalCount > 0 ? pastLastPageMessage() : state.filtering ? tx('Aramaya uygun kullanıcı bulunamadı.') : tx('Henüz kullanıcı yok.')
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Kullanıcı ara'), placeholder: tx('Ad veya kullanıcı adı') },
    facets: [
      { key: 'role', label: tx('Platform rolü'), value: state.filters.role, options: [{ value: '', label: tx('Tümü') }, { value: 'PlatformAdmin', label: tx('PlatformAdmin') }, { value: 'UserAdmin', label: tx('UserAdmin') }], onChange: (value: string) => state.setFilter('role', value) },
      { key: 'disabled', label: tx('Durum'), value: state.filters.disabled, options: [{ value: '', label: tx('Tümü') }, { value: 'false', label: tx('Etkin') }, { value: 'true', label: tx('Devre dışı') }], onChange: (value: string) => state.setFilter('disabled', value) },
    ],
    onClear: state.filtering ? state.clear : undefined,
  }
  return <div className="space-y-6">
    <PageHeader title={tx('Kullanıcılar')} description={tx('Platform Yöneticisi yetkisi çalışma alanı rolü değildir; üyelikler çalışma alanı sayfasından yönetilir.')} actions={!empty && newUser} />
    {saved && <Notice tone="success">{saved.action === 'temp' ? tx('“{0}” kullanıcısına geçici şifre atandı.', { '0': saved.name }) : saved.action === 'enabled' ? tx('“{0}” kullanıcısı etkinleştirildi.', { '0': saved.name }) : saved.action === 'disabled' ? tx('“{0}” kullanıcısı devre dışı bırakıldı.', { '0': saved.name }) : saved.action === 'deletion-cancelled' ? tx('“{0}” kullanıcısının hesap silme isteği iptal edildi.', { '0': saved.name }) : saved.created ? tx('“{0}” kullanıcısı oluşturuldu.', { '0': saved.name }) : tx('“{0}” kullanıcısı kaydedildi.', { '0': saved.name })}</Notice>}
    {Boolean(actionError) && <ErrorNotice error={actionError} />}
    {isForbidden(query.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <DataTable caption={tx('Kullanıcılar')} rows={data?.items ?? []} columns={columns} sort={sortProps(state)} keyExtractor={(user) => user.userId}
          toolbar={toolbar} rowActions={rowActions} rowActionsLabel={(user) => user.displayName}
          isPending={query.isPending} error={query.error} onRetry={() => void query.refetch()}
          emptyMessage={emptyMessage} emptyAction={empty ? newUser : undefined} onClearFilters={state.filtering ? state.clear : undefined}
          pagination={data && { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: query.isFetching }} />}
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
