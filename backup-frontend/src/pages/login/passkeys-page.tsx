import { useEffect, useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { Field } from '@/components/ui/field'
import { PasswordInput } from '@/components/ui/password-input'
import { TextInput } from '@/components/ui/text-input'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { describePasskeyError, type ErrorDescription } from '@/lib/api/failure-messages'
import { PageHeader } from '@/components/ui/page-header'
import { AccountTabs } from '@/pages/account/account-layout'
import { usePageTitle } from '@/hooks/use-page-title'
import { focusOnMount } from '@/lib/focus-on-mount'
import { DiscardDialog, UnsavedChangesGuard } from '@/features/backup-jobs/discard-changes-link'
import { useLargeScreen } from '@/hooks/use-large-screen'
import type { Passkey, PasskeyAssertionOptions, PasskeyCreationOptions, RecoveryCodes } from '@/features/auth/types'
import { apiRequest } from '@/lib/api/client'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { createCredential, getAssertion } from '@/features/auth/webauthn'
import { RecoveryCodesDialog } from '@/features/auth/recovery-codes-dialog'
import { Key, Plus } from 'lucide-react'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { useClientTable } from '@/features/lists/use-client-table'

export function PasskeysPage({ embedded = false, onDirtyChange }: { embedded?: boolean; onDirtyChange?: (dirty: boolean) => void }) {
  useLanguage()
  usePageTitle(tx('Geçiş anahtarları'))
  const cache = useQueryClient()
  const large = useLargeScreen()
  const passkeys = useQuery({
    queryKey: ['auth', 'passkeys'],
    queryFn: ({ signal }) => apiRequest<Passkey[]>('auth/passkeys', { signal })
  })

  const [addOpen, setAddOpen] = useState(false)
  const [addName, setAddName] = useState('')
  const [addPassword, setAddPassword] = useState('')
  const [addPending, setAddPending] = useState(false)
  const [addError, setAddError] = useState<ErrorDescription | null>(null)
  const [recoveryCodes, setRecoveryCodes] = useState<string[]>([])
  const [usePasskeyVerification, setUsePasskeyVerification] = useState(false)
  const hasPasskeys = (passkeys.data?.length ?? 0) > 0
  const verifyWithPasskey = usePasskeyVerification && hasPasskeys

  const [deleteTarget, setDeleteTarget] = useState<Passkey | null>(null)
  const [deletePassword, setDeletePassword] = useState('')
  const [deletePending, setDeletePending] = useState(false)
  const [deleteError, setDeleteError] = useState<ErrorDescription | null>(null)

  const dirty = Boolean((addOpen && (addName || addPassword)) || (deleteTarget && deletePassword))
  useEffect(() => onDirtyChange?.(dirty), [dirty, onDirtyChange])
  const [discarding, setDiscarding] = useState(false)
  const closeForms = () => {
    setDiscarding(false)
    setAddOpen(false)
    setAddName('')
    setAddPassword('')
    setAddError(null)
    setDeleteTarget(null)
    setDeletePassword('')
    setDeleteError(null)
  }
  const cancel = () => dirty ? setDiscarding(true) : closeForms()
  const securityChanged = () => Promise.all(['passkeys', 'security'].map(key => cache.invalidateQueries({ queryKey: ['auth', key] })))

  async function managementVerification() {
    const { options, challengeId } = await apiRequest<PasskeyAssertionOptions>(
      'auth/passkeys/second-factor/options', { method: 'POST' },
    )
    return { verificationChallengeId: challengeId, verificationResponse: await getAssertion(options) }
  }

  async function handleAdd(e: React.FormEvent) {
    e.preventDefault()
    if (!large) return
    if (!addName.trim() || (!verifyWithPasskey && !addPassword)) return
    setAddPending(true)
    setAddError(null)
    try {
      const verification = verifyWithPasskey ? await managementVerification() : { currentPassword: addPassword }
      const { options, challengeId } = await apiRequest<PasskeyCreationOptions>('auth/passkeys/register/options', { method: 'POST' })

      const credentialResponse = await createCredential(options)

      const result = await apiRequest<RecoveryCodes>('auth/passkeys/register', {
        method: 'POST',
        json: {
          challengeId,
          name: addName.trim(),
          response: credentialResponse,
          ...verification
        }
      })

      setRecoveryCodes(result.recoveryCodes ?? [])
      await securityChanged()
      setAddOpen(false)
      setAddName('')
      setAddPassword('')
    } catch (err) {
      setAddError(describePasskeyError(err))
    } finally {
      setAddPending(false)
    }
  }

  async function handleDelete(e: React.FormEvent) {
    e.preventDefault()
    if (!large) return
    if (!deleteTarget || (!verifyWithPasskey && !deletePassword)) return
    setDeletePending(true)
    setDeleteError(null)
    try {
      await apiRequest<void>(`auth/passkeys/${encodeURIComponent(deleteTarget.id)}`, {
        method: 'DELETE',
        json: verifyWithPasskey ? await managementVerification() : { currentPassword: deletePassword }
      })

      await securityChanged()
      setDeleteTarget(null)
      setDeletePassword('')
    } catch (err) {
      setDeleteError(describePasskeyError(err))
    } finally {
      setDeletePending(false)
    }
  }

  const table = useClientTable<Passkey, 'name' | 'createdAt' | 'lastUsedAt'>({
    rows: passkeys.data ?? [],
    searchText: passkey => passkey.name,
    sortValue: (passkey, key) => key === 'name' ? passkey.name : key === 'createdAt' ? passkey.createdAt : passkey.lastUsedAt,
    first: { name: 'asc', createdAt: 'desc', lastUsedAt: 'desc' },
    defaultSort: { key: 'createdAt', dir: 'desc' },
  })
  const columns: Column<Passkey>[] = [
    { key: 'name', card: 'title', header: tx('Ad'), sortable: true, render: passkey => <span className="flex items-center gap-2 font-semibold text-foreground"><Key aria-hidden="true" className="size-4 text-muted-foreground" />{passkey.name}</span> },
    { key: 'createdAt', header: tx('Kayıt tarihi'), sortable: true, render: passkey => formatDateTime(passkey.createdAt) },
    { key: 'lastUsedAt', header: tx('Son kullanım'), sortable: true, render: passkey => passkey.lastUsedAt ? formatDateTime(passkey.lastUsedAt) : '-' },
  ]
  const forms = <>
      {large && addOpen && (
        <Section card headingRef={focusOnMount} title={tx('Geçiş anahtarı ekle')}><form onSubmit={handleAdd} className="space-y-4">
          <Field label={tx('Geçiş anahtarı adı')} required>
            {(control) => (
              <TextInput
                {...control}
                placeholder={tx('Örn. MacBook Touch ID, YubiKey')}
                value={addName}
                onChange={(e) => setAddName(e.target.value)}
                required
              />
            )}
          </Field>
          {!verifyWithPasskey && <Field label={tx('Mevcut şifreniz')} hint={tx('Güvenlik doğrulaması için mevcut şifrenizi girin.')} required>
            {(control) => (
              <PasswordInput
                {...control}
                autoComplete="current-password"
                value={addPassword}
                onChange={(e) => setAddPassword(e.target.value)}
                required
              />
            )}
          </Field>}
          {hasPasskeys && <Button type="button" variant="outline" onClick={() => setUsePasskeyVerification(!usePasskeyVerification)}>
            {verifyWithPasskey ? tx('Şifreyle doğrula') : tx('Geçiş anahtarıyla doğrula')}
          </Button>}
          {addError && <ErrorNotice {...addError} />}
          <div className="flex justify-end gap-2">
            <Button
              type="button"
              variant="outline"
              disabled={addPending}
              onClick={cancel}
            >
              {tx('Vazgeç')}
            </Button>
            <Button type="submit" disabled={addPending || !addName.trim() || (!verifyWithPasskey && !addPassword)}>
              {addPending ? tx('İşleniyor…') : tx('Kaydet')}
            </Button>
          </div>
        </form></Section>
      )}

      {large && deleteTarget && (
        <Section card headingRef={focusOnMount} title={tx('Geçiş anahtarı kaldır')}><form onSubmit={handleDelete} className="space-y-4">
          <p className="text-sm text-muted-foreground">
            {tx('Bu geçiş anahtarını kaldırmak istediğinizden emin misiniz?')} (<strong>{deleteTarget.name}</strong>)
          </p>
          {!verifyWithPasskey && <Field label={tx('Mevcut şifreniz')} hint={tx('Güvenlik doğrulaması için mevcut şifrenizi girin.')} required>
            {(control) => (
              <PasswordInput
                {...control}
                autoComplete="current-password"
                value={deletePassword}
                onChange={(e) => setDeletePassword(e.target.value)}
                required
              />
            )}
          </Field>}
          {hasPasskeys && <Button type="button" variant="outline" onClick={() => setUsePasskeyVerification(!usePasskeyVerification)}>
            {verifyWithPasskey ? tx('Şifreyle doğrula') : tx('Geçiş anahtarıyla doğrula')}
          </Button>}
          {deleteError && <ErrorNotice {...deleteError} />}
          <div className="flex justify-end gap-2">
            <Button
              type="button"
              variant="outline"
              disabled={deletePending}
              onClick={cancel}
            >
              {tx('Vazgeç')}
            </Button>
            <Button type="submit" variant="destructive" disabled={deletePending || (!verifyWithPasskey && !deletePassword)}>
              {deletePending ? tx('İşleniyor…') : tx('Kaldır')}
            </Button>
          </div>
        </form></Section>
      )}
  </>
  const list = <DataTable exception="few-rows-one-field" caption={tx('Geçiş anahtarları')} rows={table.items} columns={columns} keyExtractor={passkey => passkey.id}
        sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'createdAt' | 'lastUsedAt', dir) }}
        toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Geçiş anahtarı ara'), placeholder: tx('Ad') }, onClear: () => table.setSearch('') }}
        pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
        isPending={passkeys.isPending} error={passkeys.error} onRetry={() => void passkeys.refetch()}
        emptyMessage={tx('Henüz geçiş anahtarı eklenmedi.')}
        rowActions={large ? passkey => <DropdownMenuItem onClick={() => { setDeleteTarget(passkey); setDeleteError(null); setDeletePassword('') }}>{tx('Kaldır')}</DropdownMenuItem> : undefined}
        rowActionsLabel={passkey => passkey.name} />
  return <div className="space-y-6">
      {!embedded && <PageHeader
        title={tx('Geçiş anahtarları')}
        description={tx('Geçiş anahtarlarınızı görüntüleyin ve yönetin.')}
        actions={
          large ? (
          <Button
            disabled={addOpen || addPending}
            onClick={() => {
              setAddOpen(true)
              setAddError(null)
              setAddName('')
              setAddPassword('')
            }}
          >
            <Plus aria-hidden="true" className="size-4" />
            {tx('Geçiş anahtarı ekle')}
          </Button>
          ) : undefined}
        tabs={<AccountTabs />}
      />}

      {!large && <DesktopNotice />}
      {dirty && <UnsavedChangesGuard dirty />}
      <DiscardDialog open={discarding} title={tx('Değişiklikler kaydedilmedi')} onClose={() => setDiscarding(false)} onDiscard={closeForms} />
      {recoveryCodes.length > 0 && <RecoveryCodesDialog codes={recoveryCodes} onClose={() => setRecoveryCodes([])} />}
    {embedded
      ? <>
        <Section card flush headingRef={focusOnMount} title={tx('Geçiş anahtarları')} description={tx('Geçiş anahtarlarınızı görüntüleyin ve yönetin.')}
          actions={large && <Button disabled={addOpen || addPending} onClick={() => { setAddOpen(true); setAddError(null); setAddName(''); setAddPassword('') }}><Plus aria-hidden="true" className="size-4" />{tx('Geçiş anahtarı ekle')}</Button>}>{list}</Section>
        {forms}
      </>
      : <>{forms}{list}</>}
  </div>
}
