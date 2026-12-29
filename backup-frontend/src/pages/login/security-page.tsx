import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { buttonVariants } from '@/components/ui/button-variants'
import { PasskeysPage } from '@/pages/login/passkeys-page'
import { actionName } from '@/lib/accessible-name'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { FormDialog } from '@/components/ui/form-dialog'
import { Field } from '@/components/ui/field'
import { PasswordInput } from '@/components/ui/password-input'
import { DesktopNotice, ErrorNotice, Notice } from '@/components/ui/notice'
import { PasswordField } from '@/components/ui/password-field'
import { TextInput } from '@/components/ui/text-input'
import { PageHeader } from '@/components/ui/page-header'
import { AccountTabs } from '@/pages/account/account-layout'
import { EmailVerificationRow } from './email-verification-card'
import { RecoveryCodesDialog } from '@/features/auth/recovery-codes-dialog'
import { usePageTitle } from '@/hooks/use-page-title'
import { focusOnMount } from '@/lib/focus-on-mount'
import { DiscardDialog, UnsavedChangesGuard } from '@/features/backup-jobs/discard-changes-link'
import type { RecoveryCodes, SecurityStatus, TotpSetup } from '@/features/auth/types'
import { ApiError, apiRequest } from '@/lib/api/client'
import { describeError } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'

type Open = 'password' | 'passkeys'

export function SecurityPage({ embedded = false }: { embedded?: boolean }) {
  useLanguage()
  usePageTitle(tx('Güvenlik ayarları'))
  const large = useLargeScreen()
  const [open, setOpen] = useState<Open | null>(null)
  const [dirty, setDirty] = useState(false)
  const [discarding, setDiscarding] = useState(false)
  const close = () => {
    setDiscarding(false)
    setDirty(false)
    setOpen(null)
  }
  const cache = useQueryClient()
  const security = useQuery({
    queryKey: ['auth', 'security'],
    queryFn: ({ signal }) => apiRequest<SecurityStatus>('auth/security', { signal }),
  })

  const [setupOpen, setSetupOpen] = useState(false)
  const [setupData, setSetupData] = useState<TotpSetup | null>(null)
  const [setupPassword, setSetupPassword] = useState('')
  const [setupCode, setSetupCode] = useState('')
  const [setupPending, setSetupPending] = useState(false)
  const [setupError, setSetupError] = useState<unknown>(null)

  const [codesModalOpen, setCodesModalOpen] = useState(false)
  const [issuedCodes, setIssuedCodes] = useState<string[]>([])

  const [removeOpen, setRemoveOpen] = useState(false)
  const [removePassword, setRemovePassword] = useState('')
  const [removeCode, setRemoveCode] = useState('')
  const [removePending, setRemovePending] = useState(false)
  const [removeError, setRemoveError] = useState<unknown>(null)

  const [regenOpen, setRegenOpen] = useState(false)
  const [regenPassword, setRegenPassword] = useState('')
  const [regenCode, setRegenCode] = useState('')
  const [regenPending, setRegenPending] = useState(false)
  const [regenError, setRegenError] = useState<unknown>(null)

  async function startSetup() {
    if (!large) return
    setSetupError(null)
    setSetupPassword('')
    setSetupCode('')
    setSetupPending(true)
    try {
      const data = await apiRequest<TotpSetup>('auth/security/totp/setup', { method: 'POST' })
      setSetupData(data)
      setSetupOpen(true)
    } catch (err) {
      setSetupError(err)
    } finally {
      setSetupPending(false)
    }
  }

  async function submitEnroll() {
    if (!large) return
    if (!setupData) return
    setSetupPending(true)
    setSetupError(null)
    try {
      const res = await apiRequest<RecoveryCodes>('auth/security/totp/enroll', {
        method: 'POST',
        json: {
          setupToken: setupData.setupToken,
          code: setupCode,
          currentPassword: setupPassword,
        },
      })
      setSetupOpen(false)
      setSetupData(null)
      await cache.invalidateQueries({ queryKey: ['auth', 'security'] })
      if (res.recoveryCodes.length) {
        setIssuedCodes(res.recoveryCodes)
        setCodesModalOpen(true)
      }
    } catch (err) {
      setSetupError(err)
    } finally {
      setSetupPending(false)
    }
  }

  async function submitRemove() {
    if (!large) return
    setRemovePending(true)
    setRemoveError(null)
    try {
      await apiRequest<void>('auth/security/totp/remove', {
        method: 'POST',
        json: {
          currentPassword: removePassword || undefined,
          code: removeCode || undefined,
        },
      })
      setRemoveOpen(false)
      setRemovePassword('')
      setRemoveCode('')
      await cache.invalidateQueries({ queryKey: ['auth', 'security'] })
    } catch (err) {
      setRemoveError(err)
    } finally {
      setRemovePending(false)
    }
  }

  async function submitRegenerate() {
    if (!large) return
    setRegenPending(true)
    setRegenError(null)
    try {
      const res = await apiRequest<RecoveryCodes>('auth/security/recovery-codes/regenerate', {
        method: 'POST',
        json: {
          currentPassword: regenPassword || undefined,
          code: regenCode || undefined,
        },
      })
      setRegenOpen(false)
      setRegenPassword('')
      setRegenCode('')
      await cache.invalidateQueries({ queryKey: ['auth', 'security'] })
      setIssuedCodes(res.recoveryCodes)
      setCodesModalOpen(true)
    } catch (err) {
      setRegenError(err)
    } finally {
      setRegenPending(false)
    }
  }


  const openers = useRef(new Map<Open, HTMLButtonElement | null>())
  const last = useRef<Open | null>(null)
  useEffect(() => {
    if (!open && last.current) openers.current.get(last.current)?.focus()
    last.current = open
  }, [open])
  const opener = (name: Open, label: string, title: string) => <Button ref={node => { openers.current.set(name, node) }} variant="outline" size="sm" aria-label={label === tx('Değiştir') ? tx('Değiştir: {0}', { '0': title }) : actionName(label, title)} onClick={() => setOpen(name)}>{label}</Button>
  const status = security.data
  const recovery = Boolean(status?.hasTotp || status?.hasPasskeys)

  return (
    <div className="space-y-6">
      {!embedded && <PageHeader
        title={tx('Güvenlik ayarları')}
        description={tx('İki faktörlü kimlik doğrulama ve kurtarma kodlarınızı yönetin.')}
        tabs={<AccountTabs />}
      />}

      {open ? <div className="space-y-4">
        <Button type="button" variant="ghost" onClick={() => dirty ? setDiscarding(true) : close()}>{tx('Giriş ve kurtarmaya dön')}</Button>
        {open === 'password' ? <ChangePasswordCard onDirtyChange={setDirty} /> : <PasskeysPage embedded onDirtyChange={setDirty} />}
        <DiscardDialog open={discarding} title={tx('Değişiklikler kaydedilmedi')} onClose={() => setDiscarding(false)} onDiscard={close} />
      </div> : <QueryState isPending={security.isPending} error={security.error} onRetry={() => { void security.refetch() }}>
        <Section title={tx('Giriş ve kurtarma')}>
          <div className="space-y-4">
            {status?.hasEmail === false && <Notice tone="warning">{tx('E-posta adresiniz yok. E-posta ile parola sıfırlama kullanılamaz; parolanızı yöneticiniz sıfırlayabilir.')}</Notice>}
            <SettingRows>
              <SettingRow name={tx('Şifre')} value={tx('Hesap şifreniz')} action={opener('password', tx('Değiştir'), tx('Şifre'))} />
              <SettingRow name={tx('İki faktörlü doğrulama (TOTP)')} value={<span>{status?.hasTotp ? tx('Hesabınız bir kimlik doğrulama uygulamasıyla korunuyor.') : tx('Hesabınızı bir kimlik doğrulama uygulaması (Google Authenticator vb.) ile koruyun.')}</span>} action={large && (status?.hasTotp
                ? <Button variant="destructive" size="sm" onClick={() => { setRemoveError(null); setRemoveOpen(true) }}>{tx('TOTP’yi kaldır')}</Button>
                : <Button variant="outline" size="sm" disabled={setupPending} onClick={() => { void startSetup() }}>{tx('TOTP etkinleştir')}</Button>)} />
              {recovery && <SettingRow name={tx('Kurtarma kodları')} value={tx('Kalan kullanılabilir kurtarma kodu: {0}', { '0': status!.remainingRecoveryCodes })}
                action={large && <Button variant="outline" size="sm" onClick={() => { setRegenError(null); setRegenOpen(true) }}>{tx('Kurtarma kodlarını yeniden oluştur')}</Button>} />}
              {status?.hasEmail && <EmailVerificationRow emailVerified={Boolean(status.emailVerified)} />}
              <SettingRow name={tx('Geçiş anahtarları')} value={status?.hasPasskeys ? tx('Kayıtlı') : tx('Yok')} action={embedded
                ? opener('passkeys', tx('Yönet'), tx('Geçiş anahtarları'))
                : <Link className={buttonVariants({ variant: 'outline', size: 'sm' })} aria-label={actionName(tx('Yönet'), tx('Geçiş anahtarları'))} to="/account/passkeys">{tx('Yönet')}</Link>} />
            </SettingRows>
            {!large && <DesktopNotice />}
          </div>
        </Section>
      </QueryState>}

      {large && setupOpen && setupData && (
        <FormDialog
          title={tx('İki faktörlü doğrulama kurulumu')}
          submitLabel={tx('Doğrula ve etkinleştir')}
          pendingLabel={tx('Etkinleştiriliyor...')}
          pending={setupPending}
          error={setupError}
          onSubmit={() => { void submitEnroll() }}
          onClose={() => setSetupOpen(false)}
        >
          <div className="space-y-4 text-sm">
            <p className="text-muted-foreground">
              {tx('Kimlik doğrulama uygulamanızla aşağıdaki QR kodunu tarayın veya gizli anahtarı manuel girin.')}
            </p>
            {/* oxlint-disable-next-line design-language/no-palette-classes */}
            <div
              className="mx-auto flex size-48 items-center justify-center rounded-lg bg-white p-2 [&>svg]:size-full"
              dangerouslySetInnerHTML={{ __html: setupData.qrSvg }}
            />
            <Card tone="subtle" className="p-3 text-center">
              <span className="block text-xs font-medium text-muted-foreground">{tx('Gizli anahtar')}</span>
              <code className="select-all font-mono text-sm font-semibold tracking-wider text-foreground">
                {setupData.manualEntryKey}
              </code>
            </Card>
            <Field label={tx('Mevcut şifreniz')} required>
              {(control) => (
                <PasswordInput
                  {...control}
                  autoComplete="current-password"
                  value={setupPassword}
                  onChange={(e) => setSetupPassword(e.target.value)}
                  required
                />
              )}
            </Field>
            <Field label={tx('Doğrulama kodu')} required>
              {(control) => (
                <TextInput
                  {...control}
                  inputMode="numeric"
                  placeholder="000000"
                  autoComplete="one-time-code"
                  value={setupCode}
                  onChange={(e) => setSetupCode(e.target.value)}
                  required
                />
              )}
            </Field>
          </div>
        </FormDialog>
      )}

      {codesModalOpen && <RecoveryCodesDialog codes={issuedCodes} onClose={() => setCodesModalOpen(false)} />}

      {large && removeOpen && (
        <FormDialog
          destructive
          title={tx('İki faktörlü doğrulamayı kaldır')}
          description={tx('Güvenlik doğrulaması için mevcut şifrenizi veya geçerli bir TOTP kodunu girin.')}
          submitLabel={tx('Kaldır')}
          pendingLabel={tx('Kaldırılıyor...')}
          pending={removePending}
          error={removeError}
          onSubmit={() => { void submitRemove() }}
          onClose={() => setRemoveOpen(false)}
        >
          <Field label={tx('Mevcut şifre')}>
            {(control) => (
              <PasswordInput
                {...control}
                autoComplete="current-password"
                value={removePassword}
                onChange={(e) => setRemovePassword(e.target.value)}
              />
            )}
          </Field>
          <div className="text-center text-xs text-muted-foreground">{tx('veya')}</div>
          <Field label={tx('Doğrulama kodu (TOTP)')}>
            {(control) => (
              <TextInput
                {...control}
                inputMode="numeric"
                placeholder="000000"
                value={removeCode}
                onChange={(e) => setRemoveCode(e.target.value)}
              />
            )}
          </Field>
        </FormDialog>
      )}

      {large && regenOpen && (
        <FormDialog
          title={tx('Kurtarma kodlarını yeniden oluştur')}
          description={tx('Yeni kodlar oluşturulduğunda eski tüm kurtarma kodları geçersiz hale gelir. Güvenlik doğrulaması için şifrenizi veya TOTP kodunuzu girin.')}
          submitLabel={tx('Yeniden oluştur')}
          pendingLabel={tx('Oluşturuluyor...')}
          pending={regenPending}
          error={regenError}
          onSubmit={() => { void submitRegenerate() }}
          onClose={() => setRegenOpen(false)}
        >
          <Field label={tx('Mevcut şifre')}>
            {(control) => (
              <PasswordInput
                {...control}
                autoComplete="current-password"
                value={regenPassword}
                onChange={(e) => setRegenPassword(e.target.value)}
              />
            )}
          </Field>
          <div className="text-center text-xs text-muted-foreground">{tx('veya')}</div>
          <Field label={tx('Doğrulama kodu (TOTP)')}>
            {(control) => (
              <TextInput
                {...control}
                inputMode="numeric"
                placeholder="000000"
                value={regenCode}
                onChange={(e) => setRegenCode(e.target.value)}
              />
            )}
          </Field>
        </FormDialog>
      )}
    </div>
  )
}

function ChangePasswordCard({ onDirtyChange }: { onDirtyChange: (dirty: boolean) => void }) {
  useLanguage()
  const [currentPassword, setCurrentPassword] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmation, setConfirmation] = useState('')
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>(null)
  const [currentPasswordError, setCurrentPasswordError] = useState<string>()
  const [passwordError, setPasswordError] = useState<string>()
  const [changed, setChanged] = useState(false)
  const mismatch = confirmation.length > 0 && newPassword !== confirmation
  const dirty = Boolean(currentPassword || newPassword || confirmation)
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])
  async function submit(event: FormEvent) {
    event.preventDefault()
    if (pending || mismatch) return
    setPending(true)
    setError(null)
    setCurrentPasswordError(undefined)
    setPasswordError(undefined)
    setChanged(false)
    try {
      await apiRequest('auth/change-password', { method: 'POST', json: { currentPassword, newPassword } })
      setCurrentPassword('')
      setNewPassword('')
      setConfirmation('')
      setChanged(true)
    } catch (err) {
      const code = err instanceof ApiError && err.status === 400 ? err.code : undefined
      if (code === 'invalid_password') setCurrentPasswordError(describeError(err).what)
      else if (code === 'password_same_as_current' || code === 'password_common_or_breached' || code === 'password_too_short' || code === 'password_too_long' || code === 'password_required') setPasswordError(describeError(err).what)
      else setError(err)
    } finally {
      setPending(false)
    }
  }
  return <Section headingRef={focusOnMount} title={tx('Şifre değiştir')} description={tx('Mevcut şifrenizi doğrulayıp yeni bir şifre belirleyin.')}><form className="space-y-4" onSubmit={submit}>
    {changed && <Notice tone="info">{tx('Şifreniz değiştirildi.')}</Notice>}
    {error ? <ErrorNotice error={error} /> : null}
    <Field label={tx('Mevcut şifre')} required error={currentPasswordError}>
      {control => <PasswordInput {...control} autoComplete="current-password" value={currentPassword} onChange={event => setCurrentPassword(event.target.value)} required />}
    </Field>
    <PasswordField label={tx('Yeni şifre')} required showRules error={passwordError} value={newPassword} onChange={(value) => { setNewPassword(value); setPasswordError(undefined) }} />
    <Field label={tx('Yeni şifre (tekrar)')} required error={mismatch ? tx('Yeni şifreler eşleşmiyor.') : undefined}>
      {control => <PasswordInput {...control} autoComplete="new-password" value={confirmation} onChange={event => setConfirmation(event.target.value)} required />}
    </Field>
    <Button type="submit" disabled={pending || mismatch}>{pending ? tx('Değiştiriliyor…') : tx('Şifreyi değiştir')}</Button>
    {dirty && <UnsavedChangesGuard dirty />}
  </form></Section>
}
