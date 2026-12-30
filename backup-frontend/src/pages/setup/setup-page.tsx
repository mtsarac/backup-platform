import { useEffect, useRef, useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { useQueryClient } from '@tanstack/react-query'
import { tx, useLanguage } from '@/lib/i18n'
import { AuthLayout } from '@/components/layout/auth-layout'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Field } from '@/components/ui/field'
import { ErrorNotice } from '@/components/ui/notice'
import { MIN_PASSWORD_LENGTH, PasswordField } from '@/components/ui/password-field'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import { ROUTES } from '@/lib/routes'
import { downloadRecoveryFile } from '@/lib/download-recovery-file'
import { ApiError } from '@/lib/api/client'
import { describeError, failureMessage, type ErrorDescription } from '@/lib/api/failure-messages'
import { finishPlatformSetup, setupStatusKey, startPlatformSetup, type SetupStart } from '@/features/setup/api'

const fieldNames = ['displayName', 'loginIdentifier', 'email', 'password'] as const
type FieldName = typeof fieldNames[number]

export function SetupPage() {
  useLanguage()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const headingRef = useRef<HTMLHeadingElement>(null)
  const [step, setStep] = useState<'person' | 'recovery'>('person')
  const [displayName, setDisplayName] = useState('')
  const [loginIdentifier, setLoginIdentifier] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [attempt, setAttempt] = useState<SetupStart | null>(null)
  const [downloaded, setDownloaded] = useState(false)
  const [confirmed, setConfirmed] = useState(false)
  const [pending, setPending] = useState(false)
  const [fieldErrors, setFieldErrors] = useState<Record<string, string | undefined>>({})
  const [error, setError] = useState<ErrorDescription | null>(null)

  useEffect(() => { headingRef.current?.focus() }, [step])

  const clearField = (name: FieldName) => setFieldErrors(errors => ({ ...errors, [name]: undefined }))
  const finishOnLogin = () => {
    queryClient.setQueryData(setupStatusKey, { required: false })
    navigate(ROUTES.LOGIN, { replace: true })
  }
  const resetAttempt = () => {
    setStep('person'); setAttempt(null); setDownloaded(false); setConfirmed(false)
  }
  const backToPerson = () => {
    setError(null); setFieldErrors({}); setStep('person')
  }

  async function start(event: FormEvent) {
    event.preventDefault()
    if (pending) return
    const errors: Record<string, string | undefined> = {}
    if (!displayName.trim()) errors.displayName = tx('Zorunlu bir alan boş bırakıldı.')
    if (!loginIdentifier.trim()) errors.loginIdentifier = tx('Zorunlu bir alan boş bırakıldı.')
    if (!email.trim()) errors.email = tx('Zorunlu bir alan boş bırakıldı.')
    if (password.trim().length < MIN_PASSWORD_LENGTH) errors.password = tx('Parola en az 8 karakter olmalıdır.')
    if (Object.values(errors).some(Boolean)) return setFieldErrors(errors)
    if (attempt) { setError(null); setFieldErrors({}); setStep('recovery'); return }
    setPending(true); setError(null)
    try {
      setAttempt(await startPlatformSetup()); setDownloaded(false); setConfirmed(false); setStep('recovery')
    } catch (caught) {
      if (caught instanceof ApiError && caught.code === 'setup_already_completed') finishOnLogin()
      else setError(describeError(caught))
    } finally { setPending(false) }
  }

  async function finish(event: FormEvent) {
    event.preventDefault()
    if (!attempt || !downloaded || !confirmed || pending) return
    setPending(true); setError(null)
    try {
      await finishPlatformSetup({ attemptId: attempt.attemptId, displayName: displayName.trim(), loginIdentifier: loginIdentifier.trim(), email: email.trim(), password, confirmed })
      setPassword(''); resetAttempt(); finishOnLogin()
    } catch (caught) {
      if (caught instanceof ApiError && caught.code === 'setup_already_completed') finishOnLogin()
      else if (caught instanceof ApiError && caught.status === 410) { resetAttempt(); setError(describeError(caught)) }
      else if (caught instanceof ApiError && caught.field && fieldNames.includes(caught.field as FieldName)) {
        backToPerson()
        setFieldErrors({ [caught.field]: failureMessage(caught.code) })
      } else setError(describeError(caught))
    } finally { setPending(false) }
  }

  return <AuthLayout title={tx('İlk kurulum')}>
    {step === 'person'
      ? <Section headingRef={headingRef} title={tx('Yönetici hesabı')} description={tx('İlk Platform Yöneticisi hesabını oluşturun.')}>
        <form onSubmit={start} noValidate className="space-y-4">
          <Field label={tx('Görünen ad')} required error={fieldErrors.displayName}>
            {control => <TextInput {...control} autoComplete="name" value={displayName} onChange={event => { setDisplayName(event.target.value); clearField('displayName') }} />}
          </Field>
          <Field label={tx('Kullanıcı adı')} required error={fieldErrors.loginIdentifier}>
            {control => <TextInput {...control} autoComplete="username" value={loginIdentifier} onChange={event => { setLoginIdentifier(event.target.value); clearField('loginIdentifier') }} />}
          </Field>
          <Field label={tx('E-posta adresi')} required error={fieldErrors.email}>
            {control => <TextInput {...control} type="email" autoComplete="email" value={email} onChange={event => { setEmail(event.target.value); clearField('email') }} />}
          </Field>
          <PasswordField label={tx('Şifre')} required showRules autoComplete="new-password" value={password} error={fieldErrors.password}
            onChange={value => { setPassword(value); clearField('password') }} />
          {error && <ErrorNotice {...error} />}
          <Button type="submit" className="w-full" disabled={pending}>{pending ? tx('Tamamlanıyor') : tx('İleri')}</Button>
        </form>
      </Section>
      : attempt && <Section headingRef={headingRef} title={tx('Kurtarma dosyası')} description={tx('Dosyayı indirin ve kodu kaydedin; kurulum ancak bundan sonra tamamlanır.')}>
        <form onSubmit={finish} className="space-y-4">
          <ul className="list-disc space-y-1 pl-5 text-sm text-muted-foreground">
            <li>{tx('Dosyayı ve kodu farklı yerlerde saklayın.')}</li>
          </ul>
          <Facts columns={1}>
            <Fact label={tx('Kurtarma kodu')} hint={tx('Bu kod yalnızca bir kez gösterilir. Kaydettikten sonra tekrar görüntülenemez.')}>
              <code className="break-all font-mono text-base">{attempt.code}</code>
            </Fact>
          </Facts>
          <Button type="button" variant="outline" className="w-full" onClick={() => { downloadRecoveryFile(attempt.file); setDownloaded(true) }}>
            {tx('Kurtarma dosyasını indir')}
          </Button>
          <CheckField label={tx('Kurtarma dosyasını indirdim ve kodu kaydettim.')} checked={confirmed} onChange={event => setConfirmed(event.target.checked)} />
          {error && <ErrorNotice {...error} />}
          <Button type="button" variant="outline" className="w-full" onClick={backToPerson}>{tx('Geri')}</Button>
          <Button type="submit" className="w-full" disabled={pending || !downloaded || !confirmed}>
            {pending ? tx('Tamamlanıyor') : tx('Kurulumu tamamla')}
          </Button>
        </form>
      </Section>}
  </AuthLayout>
}
